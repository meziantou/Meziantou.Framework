using Meziantou.Framework.Pdf.Content;
using Meziantou.Framework.Pdf.Objects;

namespace Meziantou.Framework.Pdf.AutoTagging;

/// <summary>
/// Tags an untagged document (ISO 32000-2, 14.8): the structure elements of the layout of its pages
/// (<see cref="LayoutAnalyzer"/>), and its content rewritten with marked content: each operator that shows text or an
/// image in a marked-content sequence of its element (14.7.5.2), the shapes, the rules and the headers and footers as
/// artifacts (14.8.2.2).
/// </summary>
internal static class AutoTagger
{
    // The entries of a property list that describe its content, whatever its structure element (14.9)
    private static readonly PdfName[] DescriptionKeys = [PdfNames.ActualText, PdfNames.Alt, PdfName.Create("E"), PdfNames.Lang];

    private static readonly HashSet<string> TextOperators = new(StringComparer.Ordinal) { "Tj", "TJ", "'", "\"" };
    private static readonly HashSet<string> PathConstruction = new(StringComparer.Ordinal) { "m", "l", "c", "v", "y", "h", "re", "W", "W*" };
    private static readonly HashSet<string> PathPainting = new(StringComparer.Ordinal) { "S", "s", "f", "F", "f*", "B", "B*", "b", "b*" };

    public static PdfAutoTagResult Tag(PdfDocument document, PdfAutoTagOptions options)
    {
        if (document.StructureTree.Exists || document.Catalog.Get<PdfDictionary>(PdfName.Create("MarkInfo"))?.GetBoolean(PdfName.Create("Marked")) is true)
            throw new InvalidOperationException("The document is already tagged");

        var result = new PdfAutoTagResult();
        var pages = document.Pages.ToList();
        var layout = LayoutAnalyzer.Analyze(pages, options.Layout);
        RemoveStructureKeys(pages);
        var root = document.StructureTree.AddElement("Document");
        foreach (var page in layout)
        {
            var elements = new Dictionary<int, PdfStructureElement>();
            var pagination = new HashSet<int>();
            foreach (var node in GroupFigures(page.Nodes))
            {
                AddNode(root, node, elements, pagination, options, result);
            }

            Rewrite(document, page.Page, elements, pagination, result);
        }

        if (options.Language is { } language && document.Language is null)
        {
            document.Language = language;
        }

        return result;
    }

    /// <summary>
    /// Removes the keys of the parent tree of a structure that the document no longer has (/StructParents, /StructParent) from
    /// the pages, their annotations, and the forms and images they paint: the new parent tree would give them other elements.
    /// </summary>
    private static void RemoveStructureKeys(List<PdfPage> pages)
    {
        var visited = new HashSet<PdfDictionary>(ReferenceEqualityComparer.Instance);
        var pending = new Stack<PdfDictionary>();
        foreach (var page in pages)
        {
            page.Dictionary.Remove(PdfNames.StructParents);
            foreach (var annotation in page.Annotations)
            {
                annotation.Dictionary.Remove(PdfNames.StructParent);
            }

            AddResources(page.Resources);
            while (pending.TryPop(out var xobjects))
            {
                foreach (var name in xobjects.Keys)
                {
                    if (xobjects.GetResolved(name) is not PdfStream stream || !visited.Add(stream.Dictionary))
                        continue;

                    stream.Dictionary.Remove(PdfNames.StructParents);
                    stream.Dictionary.Remove(PdfNames.StructParent);
                    AddResources(stream.Dictionary.Get<PdfDictionary>(PdfNames.Resources));
                }
            }
        }

        void AddResources(PdfDictionary? resources)
        {
            if (resources?.Get<PdfDictionary>(PdfNames.XObject) is { } xobjects && visited.Add(xobjects))
            {
                pending.Push(xobjects);
            }
        }
    }

    /// <summary>
    /// Gets the nodes to tag: the figures of the images a form paints are one node, since the content of the page has one
    /// operator for all of them (its Do), which is in one marked-content sequence. The figures whose operator shows a text
    /// of an element too (a form with text and images) are left out: the operator is in the element of the text.
    /// </summary>
    private static IEnumerable<TagNode> GroupFigures(IReadOnlyList<PdfLayoutNode> nodes)
    {
        var textOperations = new HashSet<int>();
        var images = new Dictionary<int, List<PdfLayoutNode>>();
        foreach (var node in nodes)
        {
            if (node.Kind == PdfLayoutNodeKind.Figure)
            {
                foreach (var operation in node.Operations)
                {
                    if (!images.TryGetValue(operation, out var list))
                    {
                        list = [];
                        images.Add(operation, list);
                    }

                    list.Add(node);
                }
            }
            else if (node.Kind is not (PdfLayoutNodeKind.Header or PdfLayoutNodeKind.Footer))
            {
                textOperations.UnionWith(node.Operations);
            }
        }

        foreach (var node in nodes)
        {
            if (node.Kind != PdfLayoutNodeKind.Figure)
            {
                yield return new TagNode(node, []);
            }
            else if (node.Operations.Count == 1 && node.Operations.First() is var operation && !textOperations.Contains(operation) && images.Remove(operation, out var group))
            {
                yield return new TagNode(node, group);
            }
        }
    }

    private static void AddNode(PdfStructureElement parent, TagNode tagNode, Dictionary<int, PdfStructureElement> elements, HashSet<int> pagination, PdfAutoTagOptions options, PdfAutoTagResult result)
    {
        var node = tagNode.Node;
        switch (node.Kind)
        {
            case PdfLayoutNodeKind.Header or PdfLayoutNodeKind.Footer:
                pagination.UnionWith(node.Operations);
                break;
            case PdfLayoutNodeKind.Heading:
                Map(parent.AddElement("H" + Math.Clamp(node.Level, 1, 6).ToString(System.Globalization.CultureInfo.InvariantCulture)), node.Operations, elements);
                result.Headings++;
                break;
            case PdfLayoutNodeKind.Paragraph:
                Map(parent.AddElement("P"), node.Operations, elements);
                result.Paragraphs++;
                break;
            case PdfLayoutNodeKind.List:
                var list = parent.AddElement("L");
                foreach (var item in node.Children)
                {
                    Map(list.AddElement("LI").AddElement("LBody"), item.Operations, elements);
                }

                result.Lists++;
                break;
            case PdfLayoutNodeKind.Table:
                var table = parent.AddElement("Table");
                var rowCount = node.Children.Count == 0 ? 0 : node.Children.Max(cell => cell.Row) + 1;
                var header = options.FirstTableRowIsHeader && rowCount > 1;
                foreach (var row in node.Children.GroupBy(cell => cell.Row).OrderBy(group => group.Key))
                {
                    var rowElement = table.AddElement("TR");
                    foreach (var cell in row.OrderBy(cell => cell.Column))
                    {
                        var isHeader = header && row.Key == 0;
                        var cellElement = rowElement.AddElement(isHeader ? "TH" : "TD");
                        if (isHeader)
                        {
                            cellElement.SetAttribute("Table", "Scope", PdfName.Create("Column"));
                        }

                        Map(cellElement, cell.Operations, elements);
                    }
                }

                result.Tables++;
                break;
            case PdfLayoutNodeKind.Figure:
                var figure = parent.AddElement("Figure");
                var alternates = tagNode.Figures
                    .Select(item => item.Image is { } image ? options.FigureAlternateText?.Invoke(image) : null)
                    .OfType<string>()
                    .Distinct(StringComparer.Ordinal)
                    .ToList();
                if (alternates.Count > 0)
                {
                    figure.AlternateDescription = string.Join('\n', alternates);
                }
                else
                {
                    result.FiguresWithoutAlternateText++;
                }

                var bounds = node.Bounds;
                foreach (var item in tagNode.Figures)
                {
                    bounds = new PdfRectangle(Math.Min(bounds.Left, item.Bounds.Left), Math.Min(bounds.Bottom, item.Bounds.Bottom), Math.Max(bounds.Right, item.Bounds.Right), Math.Max(bounds.Top, item.Bounds.Top));
                }

                // An image can be painted so large that its box is not a number of the file
                if (double.IsFinite(bounds.Left) && double.IsFinite(bounds.Bottom) && double.IsFinite(bounds.Right) && double.IsFinite(bounds.Top))
                {
                    figure.SetAttribute("Layout", "BBox", bounds.ToArray());
                }

                Map(figure, node.Operations, elements);
                result.Figures++;
                break;
        }
    }

    // The memory of an operation of the content, with the marked content written around it
    private const int SegmentCost = 128;

    /// <summary>Maps operators to an element: an operator that two nodes share is in the first one.</summary>
    private static void Map(PdfStructureElement element, IEnumerable<int> operations, Dictionary<int, PdfStructureElement> elements)
    {
        foreach (var operation in operations)
        {
            elements.TryAdd(operation, element);
        }
    }

    /// <summary>
    /// Rewrites the content of a page: the operators that show text, paint an image or a form are each in a marked-content
    /// sequence of their element, or are artifacts; a path is an artifact from its first construction operator to its
    /// painting operator, since marked content cannot split a path object (8.5.1). The marked content of the structure that
    /// the document lost (a page copied from a tagged document) is removed: an identifier is unique in a content stream
    /// (14.7.5.1), and an artifact has no content of an element.
    /// </summary>
    private static void Rewrite(PdfDocument document, PdfPage page, Dictionary<int, PdfStructureElement> elements, HashSet<int> pagination, PdfAutoTagResult result)
    {
        // The operators are copied as they are, from the bytes of the content: only the marked-content operators are
        // added, so that the numbers keep their precision and the rendering does not change
        var data = page.GetContentData();
        var reader = new ContentStreamReader(data);
        var operands = new List<PdfObject>();
        var output = new List<Segment>();
        var memory = ContentMemoryBudget.Create(document);
        var pathStart = -1;
        var index = -1;
        var tree = document.StructureTree;
        var position = reader.Position;
        var properties = page.Resources?.Get<PdfDictionary>(PdfNames.Properties);
        MapReplacedText(data, properties, elements, pagination);

        // Whether the end of each open marked-content sequence of the content is removed, as its start is
        var openSequences = new Stack<bool>();
        while (reader.TryRead(operands, out var name))
        {
            index++;
            memory.Charge(SegmentCost);
            var operation = new Segment(position, reader.Position, null, []);
            position = reader.Position;
            if (name is "BMC" or "BDC")
            {
                var sequence = GetKeptSequence(operation, operands, properties);
                openSequences.Push(sequence is null);
                if (sequence is not null)
                {
                    output.Add(sequence);
                }

                continue;
            }

            if (name == "EMC")
            {
                if (!openSequences.TryPop(out var isRemoved) || !isRemoved)
                {
                    output.Add(operation);
                }

                continue;
            }

            if (PathConstruction.Contains(name))
            {
                if (pathStart < 0)
                {
                    pathStart = output.Count;
                }

                output.Add(operation);
                continue;
            }

            if (PathPainting.Contains(name))
            {
                output.Insert(pathStart >= 0 ? pathStart : output.Count, Segment.Operator("BMC", PdfName.Create("Artifact")));
                output.Add(operation);
                output.Add(Segment.Operator("EMC"));
                pathStart = -1;
                result.Artifacts++;
                continue;
            }

            if (name == "n")
            {
                pathStart = -1;
                output.Add(operation);
                continue;
            }

            // An inline image cut by the end of the content (no EI) has all the bytes after ID as its data: anything written
            // after it, a marked-content operator or a line break, would be read as data and change the image. It is the last
            // operation: it is copied as it is, outside of marked content.
            if (name == "BI" && reader.Position >= data.Length && !EndsWithEndInlineImage(data.AsSpan(operation.Start, operation.End - operation.Start)))
            {
                output.Add(operation with { IsLast = true });
                break;
            }

            var paints = TextOperators.Contains(name) || name is "Do" or "BI" or "sh";
            if (!paints)
            {
                output.Add(operation);
                continue;
            }

            if (elements.TryGetValue(index, out var element))
            {
                var mcid = tree.AddMarkedContent(element, page);
                output.Add(Segment.Operator("BDC", PdfName.Create(element.Type), new PdfDictionary { [PdfName.Create("MCID")] = PdfInteger.Get(mcid) }));
            }
            else if (pagination.Contains(index))
            {
                output.Add(Segment.Operator("BDC", PdfNames.Artifact, new PdfDictionary { [PdfNames.Type] = PdfName.Create("Pagination") }));
                result.Artifacts++;
            }
            else
            {
                output.Add(Segment.Operator("BMC", PdfNames.Artifact));
                result.Artifacts++;
            }

            output.Add(operation);
            output.Add(Segment.Operator("EMC"));
        }

        var writer = new Writing.PdfByteWriter(data.Length + (output.Count * 16));
        foreach (var segment in output)
        {
            if (segment.Name is { } name)
            {
                ContentStreamWriter.Write(writer, name, segment.Operands);
            }
            else
            {
                writer.Write(data.AsSpan(segment.Start, segment.End - segment.Start));
            }

            // The bytes of an operation can end with its operator: a new line separates it from the next one
            if (!segment.IsLast)
            {
                writer.WriteNewLine();
            }
        }

        page.Dictionary[PdfNames.Contents] = document.Objects.Add(new PdfStream(new PdfDictionary(), writer.ToArray()));
    }

    /// <summary>
    /// Maps the operators of the sequences that have a replacement text (<c>/ActualText</c>, 14.9.4): the text extraction
    /// gives one text for all of them, at one operator, so the others are in its element, or are pagination as it is.
    /// </summary>
    private static void MapReplacedText(byte[] data, PdfDictionary? properties, Dictionary<int, PdfStructureElement> elements, HashSet<int> pagination)
    {
        if (data.AsSpan().IndexOf("BDC"u8) < 0)
            return;

        var reader = new ContentStreamReader(data);
        var operands = new List<PdfObject>();
        var operations = new List<int>();
        var index = -1;
        var depth = 0;

        // The depth of the sequence that has the replacement text: those inside it are replaced too
        var replacedDepth = -1;
        while (reader.TryRead(operands, out var name))
        {
            index++;
            switch (name)
            {
                case "BMC":
                    depth++;
                    break;
                case "BDC":
                    depth++;
                    if (replacedDepth < 0 && GetPropertyList(operands, properties)?.GetResolved(PdfNames.ActualText) is PdfString)
                    {
                        replacedDepth = depth;
                        operations.Clear();
                    }

                    break;
                case "EMC" when depth > 0:
                    if (depth == replacedDepth)
                    {
                        MapOperations(index);
                        replacedDepth = -1;
                    }

                    depth--;
                    break;
                case "Do" when replacedDepth >= 0:
                    operations.Add(index);
                    break;
                case var _ when replacedDepth >= 0 && TextOperators.Contains(name):
                    operations.Add(index);
                    break;
            }
        }

        // A sequence the content does not end ends with it
        if (replacedDepth >= 0)
        {
            MapOperations(index);
        }

        void MapOperations(int end)
        {
            // The text of a sequence without glyphs is at its end; an image of the sequence can have its own figure
            var element = operations.Append(end).Select(operation => elements.GetValueOrDefault(operation)).FirstOrDefault(element => element is not null && element.Type != "Figure");
            if (element is not null)
            {
                Map(element, operations, elements);
            }
            else if (operations.Exists(pagination.Contains))
            {
                pagination.UnionWith(operations);
            }
        }
    }

    /// <summary>
    /// Gets the operator that starts a marked-content sequence of the original content, or <see langword="null"/> to remove
    /// the sequence: those of a structure element and the artifacts. A sequence of an element that also gives a text for its
    /// content (such as /ActualText) keeps it, without its identifier.
    /// </summary>
    private static Segment? GetKeptSequence(Segment operation, List<PdfObject> operands, PdfDictionary? properties)
    {
        if (operands is [PdfName tag, ..] && tag == PdfNames.Artifact)
            return null;

        var list = GetPropertyList(operands, properties);
        if (list is null || !list.ContainsKey(PdfNames.MCID))
            return operation;

        // The list can be used by other pages: the entries are written in the content
        var descriptions = new PdfDictionary();
        foreach (var key in DescriptionKeys)
        {
            if (list.GetResolved(key) is PdfString value)
            {
                descriptions[key] = value;
            }
        }

        return descriptions.Count == 0 ? null : Segment.Operator("BDC", operands[0], descriptions);
    }

    /// <summary>Gets the property list of a marked-content operator: inline, or a resource (14.6.2).</summary>
    private static PdfDictionary? GetPropertyList(List<PdfObject> operands, PdfDictionary? properties) => operands is [_, var operand] ? operand switch
    {
        PdfDictionary dictionary => dictionary,
        PdfName name => properties?.Get<PdfDictionary>(name),
        _ => null,
    } : null;

    /// <summary>A node to tag, and the figures it stands for when it is a figure: itself, and the other images of its form.</summary>
    private sealed record TagNode(PdfLayoutNode Node, IReadOnlyList<PdfLayoutNode> Figures);

    /// <summary>An operation of the content: its bytes in the original content, or a marked-content operator to write.</summary>
    private sealed record Segment(int Start, int End, string? Name, PdfObject[] Operands)
    {
        /// <summary>Gets whether nothing can be written after the segment (an inline image cut by the end of the content).</summary>
        public bool IsLast { get; init; }

        public static Segment Operator(string name, params PdfObject[] operands) => new(0, 0, name, operands);
    }

    /// <summary>Indicates whether the bytes of an inline image end with its EI operator.</summary>
    private static bool EndsWithEndInlineImage(ReadOnlySpan<byte> operation)
    {
        operation = operation.TrimEnd(" \t\r\n\f\0"u8);
        return operation.EndsWith("EI"u8);
    }
}
