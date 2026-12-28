using System.Globalization;
using Meziantou.Framework.Pdf.Objects;

namespace Meziantou.Framework.Pdf.Layout;

/// <summary>
/// Lays out the blocks of a flow document in pages, then writes them: the commands of each page, in marked content of
/// their structure elements or as artifacts, the links, and the outline. A table of contents needs the pages of the
/// headings: the layout runs again until they are stable.
/// </summary>
internal sealed class FlowLayout
{
    // The passes of a document with a table of contents: its entries change the pages of the headings that follow it
    private const int MaxPasses = 4;

    // The nesting of the blocks: lists in lists, tables in cells
    private const int MaxDepth = 32;

    // The page number of the table of contents is reserved this width
    private const double PageNumberWidth = 36;

    private static readonly double[] HeadingScales = [2, 1.6, 1.35, 1.2, 1.1, 1];

    private readonly PdfFlowOptions _options;
    private readonly IReadOnlyList<PlacedHeading> _previousHeadings;
    private readonly ParagraphLines _paragraphLines;
    private IPdfHyphenator? _defaultHyphenator;

    private FlowLayout(PdfFlowOptions options, IReadOnlyList<PlacedHeading> previousHeadings, ParagraphLines paragraphLines)
    {
        _options = options;
        _previousHeadings = previousHeadings;
        _paragraphLines = paragraphLines;
        Root = new StructNode("Document", parent: null);
        Pages = new PageArea(options);
    }

    public StructNode Root { get; }

    public PageArea Pages { get; }

    public List<PlacedHeading> Headings { get; } = [];

    public static PdfDocument Build(PdfFlowDocument flow)
    {
        var options = flow.Options;
        var hasTableOfContents = flow.Blocks.Any(block => block is TableOfContentsBlock);
        IReadOnlyList<PlacedHeading> headings = [];
        var paragraphLines = new ParagraphLines();
        FlowLayout layout;
        var pass = 0;
        while (true)
        {
            layout = new FlowLayout(options, headings, paragraphLines);
            layout.LayoutBlocks(layout.Pages, flow.Blocks, layout.Root, depth: 0);
            pass++;
            if (!hasTableOfContents || pass >= MaxPasses || layout.Headings.SequenceEqual(headings))
                break;

            headings = layout.Headings;
        }

        return layout.Write();
    }

    // The hyphenator of the paragraphs: the one of the options, or the dictionary of the language of the document
    private IPdfHyphenator? DefaultHyphenator => _defaultHyphenator ??= _options.Hyphenator ?? PdfDictionaryHyphenator.FromLanguage(_options.Language);

    private PdfFont HeadingFont => _options.HeadingFont ?? (_options.Font is var font && font.PostScriptName == "Helvetica" ? PdfFont.GetStandardFont(PdfStandardFont.HelveticaBold) : _options.Font);

    private void LayoutBlocks(FlowArea area, List<FlowBlock> blocks, StructNode parent, int depth)
    {
        if (depth > MaxDepth)
            throw new ArgumentException("The blocks are nested too deeply", nameof(blocks));

        for (var i = 0; i < blocks.Count; i++)
        {
            switch (blocks[i])
            {
                case ParagraphBlock paragraph:
                    LayoutParagraph(area, paragraph, parent, paragraph.HeadingLevel > 0 && area.CanBreak ? GetKeptHeight(area, blocks, i, depth) : 0);
                    break;
                case ListBlock list:
                    LayoutList(area, list, parent, depth);
                    break;
                case ImageBlock image:
                    LayoutImage(area, image, parent);
                    break;
                case DrawingBlock drawing:
                    LayoutDrawing(area, drawing, parent);
                    break;
                case TableBlock table:
                    LayoutTable(area, table, parent, depth);
                    break;
                case RuleBlock rule:
                    area.EnsureSpace(GetHeight(rule));
                    area.Advance(4);
                    area.Add(new LineCommand(null, area.Left, area.Y, area.Left + area.Width, area.Y, rule.Width, rule.Color));
                    area.Advance(rule.Width + 4);
                    break;
                case SpacerBlock spacer:
                    if (!area.AtTop)
                    {
                        area.Y -= Math.Min(spacer.Height, Math.Max(0, area.Available));
                    }

                    break;
                case PageBreakBlock when area is PageArea pages:
                    if (!pages.AtTop || pages.Pages[^1].Count > 0)
                    {
                        pages.NewPage();
                    }

                    break;
                case ColumnsBlock columns when area is PageArea pages:
                    // Columns that would not hold a line start on the next page
                    if (!pages.AtTop && pages.Available < _options.FontSize * _options.LineHeight * 2)
                    {
                        pages.NewPage();
                    }

                    pages.BeginColumns(columns.Count, columns.Gap);
                    LayoutBlocks(pages, columns.Blocks, parent, depth + 1);
                    pages.EndColumns();
                    break;
                case TableOfContentsBlock tableOfContents:
                    LayoutTableOfContents(area, tableOfContents, parent);
                    break;
            }
        }
    }

    /// <summary>
    /// Splits the runs whose font does not have every character into runs of one font: each grapheme cluster has the first
    /// of the font and the fallback fonts of its style that has its glyphs.
    /// </summary>
    private FlowRun[] ApplyFallbackFonts(FlowRun[] runs, PdfParagraphStyle? style, int headingLevel)
    {
        List<FlowRun>? result = null;
        for (var i = 0; i < runs.Length; i++)
        {
            var run = runs[i];
            var fallbackFonts = run.Style?.FallbackFonts ?? style?.TextStyle?.FallbackFonts ?? _options.FallbackFonts;
            if (fallbackFonts is { Count: > 0 })
            {
                var font = Resolve(run, style, headingLevel).Font;

                // A tab is shown as a space, which the font of the run has
                run = run with { Text = run.Text.Replace('\t', ' ') };
                var parts = FontFallback.Split(run.Text, font, fallbackFonts);
                if (parts.Count > 1 || (parts.Count == 1 && !ReferenceEquals(parts[0].Font, font)))
                {
                    result ??= [.. runs.AsSpan(0, i)];
                    foreach (var (start, length, partFont) in parts)
                    {
                        result.Add(run with { Text = run.Text.Substring(start, length), Style = (run.Style ?? new PdfTextStyle()) with { Font = partFont } });
                    }

                    continue;
                }
            }

            result?.Add(run);
        }

        return result is null ? runs : [.. result];
    }

    private (PdfFont Font, double Size, PdfColor Color) Resolve(FlowRun run, PdfParagraphStyle? style, int headingLevel)
    {
        var baseStyle = style?.TextStyle;
        var font = run.Style?.Font ?? baseStyle?.Font ?? (headingLevel > 0 ? HeadingFont : _options.Font);
        var size = run.Style?.FontSize ?? baseStyle?.FontSize ?? (headingLevel > 0 ? _options.FontSize * HeadingScales[headingLevel - 1] : _options.FontSize);
        var color = run.Style?.Color ?? baseStyle?.Color ?? _options.TextColor;
        return (font, size, color);
    }

    /// <summary>Lays out a paragraph or a heading.</summary>
    /// <param name="area">The area.</param>
    /// <param name="paragraph">The paragraph.</param>
    /// <param name="parent">The structure element that contains it.</param>
    /// <param name="keptHeight">The height of a heading and of what stays with it (<see cref="GetKeptHeight"/>), or 0.</param>
    private void LayoutParagraph(FlowArea area, ParagraphBlock paragraph, StructNode parent, double keptHeight)
    {
        var level = paragraph.HeadingLevel;
        var style = paragraph.Style;
        var node = parent.Add(level > 0 ? "H" + level.ToString(CultureInfo.InvariantCulture) : "P");
        var (spaceBefore, spaceAfter) = GetSpaces(paragraph);
        var indent = GetIndent(paragraph, area.Width);
        var lines = GetLines(paragraph, area.Width - indent);
        if (!area.AtTop)
        {
            area.Y -= spaceBefore;
        }

        // A heading stays with the start of the block that follows it
        if (keptHeight > 0)
        {
            area.EnsureSpace(keptHeight);
        }

        var text = string.Concat(paragraph.Runs.Select(run => run.Text));
        var rightToLeft = FlowText.IsRightToLeft(text);
        var alignment = style?.Alignment ?? area.TextAlignment ?? (rightToLeft ? PdfTextAlignment.Right : PdfTextAlignment.Left);
        var links = new Dictionary<int, StructNode>();
        var first = true;
        foreach (var line in lines)
        {
            area.EnsureSpace(line.Height);
            if (first && level > 0)
            {
                AddHeading(area, level, text, area.Y);
            }

            first = false;
            var baseline = area.Y - line.Ascent;
            PlaceLine(area, line, node, links, baseline, area.Left + (rightToLeft ? 0 : indent), area.Width - indent, alignment);
            area.Advance(line.Height);
        }

        area.Y -= Math.Min(spaceAfter, Math.Max(0, area.Available));
    }

    private (double Before, double After) GetSpaces(ParagraphBlock paragraph)
    {
        var level = paragraph.HeadingLevel;
        var size = Resolve(default, paragraph.Style, level).Size;
        return (paragraph.Style?.SpaceBefore ?? (level > 0 ? size * 0.6 : 0), paragraph.Style?.SpaceAfter ?? (level > 0 ? size * 0.3 : _options.ParagraphSpacing));
    }

    private static double GetIndent(ParagraphBlock paragraph, double width) => Math.Clamp(paragraph.Style?.Indent ?? 0, 0, width * 0.9);

    /// <summary>
    /// Gets the height of a heading and of what stays on its page: the headings that follow it, and the start of the first
    /// block after them (at least three lines of the body), or 0 for the last block. What does not fit a page is left out:
    /// the heading is then on the page of the headings that follow it, or of the next lines.
    /// </summary>
    private double GetKeptHeight(FlowArea area, List<FlowBlock> blocks, int index, int depth)
    {
        if (index + 1 >= blocks.Count)
            return 0;

        // The space before the heading is already there. The height is a sum of the heights the blocks are placed with one
        // by one: the tolerance keeps the last one on the page when they fill it
        const double Tolerance = 1e-6;
        var before = GetSpaces((ParagraphBlock)blocks[index]).Before;
        var height = MeasureStart(blocks, index, area.Width, area.FullHeight, depth, headingsOnly: false) - before + Tolerance;
        if (height > area.FullHeight)
        {
            height = MeasureStart(blocks, index, area.Width, area.FullHeight, depth, headingsOnly: true) - before + Tolerance;
        }

        if (height > area.FullHeight)
        {
            height = GetHeight(GetLines((ParagraphBlock)blocks[index], area.Width - GetIndent((ParagraphBlock)blocks[index], area.Width))) + BodyLinesHeight;
        }

        return height;
    }

    // The lines of the body a heading is never left without
    private double BodyLinesHeight => _options.FontSize * _options.LineHeight * 3;

    private static double GetHeight(List<FlowLine> lines) => lines.Sum(line => line.Height);

    /// <summary>
    /// Gets the height of what the start of some blocks needs to be on one page: the headings and the spaces, then the first
    /// block after them, or its first part when it can be split. It is more than <paramref name="fullHeight"/>, whatever the
    /// number of headings, when they do not fit a page.
    /// </summary>
    private double MeasureStart(List<FlowBlock> blocks, int index, double width, double fullHeight, int depth, bool headingsOnly)
    {
        // The headings and the spaces before the block, and their height
        var end = index;
        var height = 0d;
        while (end < blocks.Count && height <= fullHeight)
        {
            if (blocks[end] is ParagraphBlock { HeadingLevel: > 0 } heading)
            {
                var (before, after) = GetSpaces(heading);
                height += before + GetHeight(GetLines(heading, width - GetIndent(heading, width))) + after;
            }
            else if (blocks[end] is SpacerBlock spacer)
            {
                height += spacer.Height;
            }
            else
            {
                break;
            }

            end++;
        }

        if (height > fullHeight)
            return height;

        var result = end < blocks.Count && !headingsOnly && depth <= MaxDepth ? MeasureFirstPart(blocks[end], width, fullHeight, depth) : 0;
        for (var i = end - 1; i >= index; i--)
        {
            if (blocks[i] is ParagraphBlock heading)
            {
                var (before, after) = GetSpaces(heading);
                result = before + GetHeight(GetLines(heading, width - GetIndent(heading, width))) + (i + 1 < blocks.Count ? Math.Max(BodyLinesHeight, after + result) : 0);
            }
            else
            {
                result += ((SpacerBlock)blocks[i]).Height;
            }
        }

        return result;
    }

    /// <summary>Gets the height of the part of a block that is not split: its first line, an image, the first rows of a table.</summary>
    private double MeasureFirstPart(FlowBlock block, double width, double fullHeight, int depth)
    {
        switch (block)
        {
            case ParagraphBlock paragraph:
                return GetSpaces(paragraph).Before + GetLines(paragraph, width - GetIndent(paragraph, width))[0].Height;

            case ImageBlock image:
                return GetSize(image, width, fullHeight).Height;

            case DrawingBlock drawing:
                return drawing.Height * GetScale(drawing, width, fullHeight);

            case RuleBlock rule:
                return GetHeight(rule);

            case ListBlock { Items: [var firstItem, ..] } list:
                return Math.Max(_options.FontSize * _options.LineHeight, MeasureStart(firstItem, 0, Math.Max(1, width - GetLabelWidth(list)), fullHeight, depth + 1, headingsOnly: false));

            case ColumnsBlock columns:
                return MeasureStart(columns.Blocks, 0, PageArea.GetColumnWidth(width, columns.Count, columns.Gap), fullHeight, depth + 1, headingsOnly: false);

            case TableBlock table:
                return MeasureFirstRows(table, width, fullHeight, depth);

            default:
                return 0;
        }
    }

    private static double GetHeight(RuleBlock rule) => rule.Width + 8;

    private static (double Width, double Height) GetSize(ImageBlock block, double availableWidth, double fullHeight)
    {
        var image = block.Image;
        var width = Math.Min(block.Width ?? Math.Min(image.Width, availableWidth), availableWidth);
        var height = width * image.Height / Math.Max(1, image.Width);
        if (height > fullHeight)
        {
            width *= fullHeight / height;
            height = fullHeight;
        }

        return (width, height);
    }

    // A drawing is scaled down to the width of the column, and to the height of a page
    private static double GetScale(DrawingBlock block, double availableWidth, double fullHeight)
    {
        var scale = Math.Min(1, availableWidth / block.Width);
        return block.Height * scale > fullHeight ? fullHeight / block.Height : scale;
    }

    private List<FlowLine> GetLines(ParagraphBlock paragraph, double width)
    {
        return _paragraphLines.GetLines(paragraph, width, () =>
        {
            var level = paragraph.HeadingLevel;
            var style = paragraph.Style;
            var hyphenator = level == 0 && (style?.Hyphenate ?? _options.Hyphenate) ? style?.Hyphenator ?? DefaultHyphenator : null;
            return FlowText.Break(ApplyFallbackFonts(paragraph.Runs, style, level), run => Resolve(run, style, level), width, _options.LineHeight, hyphenator);
        });
    }

    /// <summary>Lays out a text of the document that is not a paragraph (the label of a list item, a page number, the header or the footer) on one line, in the fonts of the options.</summary>
    private FlowLine CreateLine(string text, double size)
    {
        return FlowText.CreateLine(ApplyFallbackFonts([new FlowRun(text, null, null)], null, 0), run => Resolve(run, null, 0) with { Size = size }, _options.LineHeight);
    }

    /// <summary>
    /// Places the fragments of a line: aligned, each one where the order of the directions of the text puts it (UAX #9),
    /// the words of a justified line spread. The commands are in the reading order.
    /// </summary>
    private static void PlaceLine(FlowArea area, FlowLine line, StructNode node, Dictionary<int, StructNode> links, double baseline, double left, double width, PdfTextAlignment alignment)
    {
        var isJustified = alignment == PdfTextAlignment.Justify && !line.EndsParagraph;
        var fragments = isJustified ? line.GetWords() : line.Fragments;
        var gaps = isJustified ? fragments.Count(fragment => fragment.Text == " ") : 0;
        var extra = gaps > 0 ? Math.Max(0, width - line.Width) / gaps : 0;
        var x = alignment switch
        {
            PdfTextAlignment.Center => left + ((width - line.Width) / 2),
            PdfTextAlignment.Right => left + width - line.Width,

            // A line that is not spread starts at the start of a right-to-left paragraph: its right
            PdfTextAlignment.Justify when line.RightToLeft => left + width - fragments.Sum(fragment => FlowLine.GetPlacedWidth(fragment, extra)),
            _ => left,
        };

        var positions = FlowLine.GetPositions(fragments, x, extra);
        for (var i = 0; i < fragments.Count; i++)
        {
            var fragment = fragments[i];
            if (fragment.Text != " " || extra == 0)
            {
                var target = node;
                if (fragment.Link is { } uri)
                {
                    if (!links.TryGetValue(fragment.RunIndex, out var link))
                    {
                        link = node.Add("Link");
                        links.Add(fragment.RunIndex, link);
                    }

                    target = link;
                    var descent = fragment.Size * 0.25;
                    area.Add(new LinkCommand(link, new PdfRectangle(positions[i], baseline - descent, positions[i] + fragment.Width, baseline + fragment.Size), uri, -1, fragment.Text));
                }

                area.Add(new TextCommand(target, fragment.ShownText, fragment.Font, fragment.Size, fragment.Color, positions[i], baseline, fragment.Shaped, fragment.ActualText));
            }
        }
    }

    private void LayoutList(FlowArea area, ListBlock list, StructNode parent, int depth)
    {
        var node = parent.Add("L");
        if (list.Ordered)
        {
            node.Attributes.Add(("List", "ListNumbering", PdfName.Create("Decimal")));
        }
        else
        {
            node.Attributes.Add(("List", "ListNumbering", PdfName.Create("Disc")));
        }

        var labelWidth = GetLabelWidth(list);
        for (var i = 0; i < list.Items.Count; i++)
        {
            var item = node.Add("LI");
            var label = list.Ordered ? (i + 1).ToString(CultureInfo.InvariantCulture) + "." : "•";
            area.EnsureSpace(_options.FontSize * _options.LineHeight);
            var top = area.Y;
            var labelNode = item.Add("Lbl");
            var body = item.Add("LBody");
            var line = CreateLine(label, _options.FontSize);

            // The body is laid out in the space after the label, also in the columns it continues in
            var labelLeft = area.Left;
            var parts = GetParts(area);
            var labelPage = parts is null ? -1 : parts.Count - 1;
            var commandsBefore = parts is null ? 0 : parts[^1].Count;
            area.Indent += labelWidth;
            LayoutBlocks(area, list.Items[i], body, depth + 1);
            area.Indent -= labelWidth;

            // The label is on the first line of the body, which can be in the next column, before it in reading order
            var (bodyPage, bodyIndex, bodyTop, bodyLeft) = FindFirstText(area, body, labelPage, commandsBefore) ?? (labelPage, commandsBefore, top, labelLeft + labelWidth);
            var positions = FlowLine.GetPositions(line.Fragments, bodyLeft - labelWidth, spaceExtra: 0);
            for (var j = 0; j < positions.Length; j++)
            {
                var fragment = line.Fragments[j];
                Insert(area, new TextCommand(labelNode, fragment.ShownText, fragment.Font, fragment.Size, fragment.Color, positions[j], bodyTop - line.Ascent, fragment.Shaped, fragment.ActualText), bodyPage, bodyIndex + j);
            }
        }

        area.Y -= Math.Min(_options.ParagraphSpacing, Math.Max(0, area.Available));
    }

    private double GetLabelWidth(ListBlock list) => CreateLine(list.Ordered ? list.Items.Count.ToString(CultureInfo.InvariantCulture) + ". " : "•  ", _options.FontSize).Width + 4;

    /// <summary>
    /// Gets where the first line of the body of a list item is, from its first text command: the page, the index of the
    /// command (the label is drawn before it, in reading order), and its top and left (the label is on that line).
    /// </summary>
    private static (int Page, int Index, double Top, double Left)? FindFirstText(FlowArea area, StructNode body, int page, int start)
    {
        if (GetParts(area) is not { } parts || page < 0)
            return null;

        for (var i = page; i < parts.Count; i++)
        {
            if (Find(parts[i], i == page ? start : 0, i) is { } found)
                return found;
        }

        return null;

        (int, int, double, double)? Find(List<DrawCommand> commands, int from, int pageIndex)
        {
            for (var i = from; i < commands.Count; i++)
            {
                if (commands[i] is TextCommand text && text.Node is { } node && IsDescendant(node, body))
                    return (pageIndex, i, text.Y + (text.Font.Ascent * text.Size / 1000), GetLineLeft(commands, i, text));
            }

            return null;
        }

        // The first text in reading order is not the leftmost one of a line with right-to-left text
        static double GetLineLeft(List<DrawCommand> commands, int index, TextCommand first)
        {
            var left = first.X;
            for (var i = index + 1; i < commands.Count; i++)
            {
                if (commands[i] is LinkCommand)
                    continue;

                if (commands[i] is not TextCommand text || text.Y != first.Y)
                    break;

                left = Math.Min(left, text.X);
            }

            return left;
        }
    }

    /// <summary>Inserts a command before another one of a page the area may have left, such as the label of a list item before the first line of its body.</summary>
    private static void Insert(FlowArea area, DrawCommand command, int page, int index)
    {
        if (GetParts(area) is not { } parts || page < 0 || page >= parts.Count)
        {
            area.Add(command);
            return;
        }

        var commands = parts[page];
        commands.Insert(Math.Clamp(index, 0, commands.Count), command);
    }

    /// <summary>Gets the commands of the parts of an area: its pages, or the parts of a cell.</summary>
    private static List<List<DrawCommand>>? GetParts(FlowArea area) => area switch
    {
        PageArea pages => pages.Pages,
        CellArea cell => cell.Parts,
        _ => null,
    };

    private static bool IsDescendant(StructNode node, StructNode ancestor)
    {
        for (var current = node; current is not null; current = current.Parent)
        {
            if (ReferenceEquals(current, ancestor))
                return true;
        }

        return false;
    }

    private void LayoutImage(FlowArea area, ImageBlock block, StructNode parent)
    {
        var (width, height) = GetSize(block, area.Width, area.FullHeight);
        area.EnsureSpace(height);

        // The parts of a table row split between pages can all be lower than a page
        if (height > area.Available && area.Available > 0)
        {
            width *= area.Available / height;
            height = area.Available;
        }

        var node = parent.Add("Figure");
        node.AlternateDescription = block.AlternateDescription;
        var rectangle = new PdfRectangle(area.Left, area.Y - height, area.Left + width, area.Y);
        area.Add(new ImageCommand(node, block.Image, rectangle));
        area.Advance(height);
        area.Y -= Math.Min(_options.ParagraphSpacing, Math.Max(0, area.Available));
    }

    private void LayoutDrawing(FlowArea area, DrawingBlock block, StructNode parent)
    {
        var scale = GetScale(block, area.Width, area.FullHeight);
        area.EnsureSpace(block.Height * scale);

        // The parts of a table row split between pages can all be lower than a page
        if (block.Height * scale > area.Available && area.Available > 0)
        {
            scale = area.Available / block.Height;
        }

        var width = block.Width * scale;
        var height = block.Height * scale;
        StructNode? node = null;
        if (block.AlternateDescription is { } alternateDescription)
        {
            node = parent.Add("Figure");
            node.AlternateDescription = alternateDescription;
        }

        area.Add(new DrawingCommand(node, new PdfRectangle(area.Left, area.Y - height, area.Left + width, area.Y), scale, block.Draw));
        area.Advance(height);
        area.Y -= Math.Min(_options.ParagraphSpacing, Math.Max(0, area.Available));
    }

    private void LayoutTableOfContents(FlowArea area, TableOfContentsBlock block, StructNode parent)
    {
        var node = parent.Add("TOC");
        var titleStyle = new PdfParagraphStyle { TextStyle = new PdfTextStyle { Font = HeadingFont, FontSize = _options.FontSize * HeadingScales[1] }, SpaceAfter = _options.FontSize };
        LayoutParagraph(area, new ParagraphBlock([new FlowRun(block.Title, null, null)], titleStyle, HeadingLevel: 0), node, keptHeight: 0);
        node.Children[^1].Children.Clear();
        for (var i = 0; i < _previousHeadings.Count; i++)
        {
            var heading = _previousHeadings[i];
            if (heading.Level > 3)
                continue;

            var entry = node.Add("TOCI");
            var link = entry.Add("Link");
            var indent = (heading.Level - 1) * _options.FontSize * 1.5;
            var number = (heading.PageIndex + 1).ToString(CultureInfo.InvariantCulture);
            var lines = FlowText.Break(ApplyFallbackFonts([new FlowRun(heading.Text, null, null)], null, 0), run => Resolve(run, null, 0), Math.Max(1, area.Width - indent - PageNumberWidth), _options.LineHeight);
            for (var j = 0; j < lines.Count; j++)
            {
                var line = lines[j];
                area.EnsureSpace(line.Height);
                var baseline = area.Y - line.Ascent;
                PlaceLine(area, line, link, [], baseline, area.Left + indent, area.Width - indent, PdfTextAlignment.Left);
                if (j == lines.Count - 1)
                {
                    PlaceLine(area, CreateLine(number, _options.FontSize), link, [], baseline, area.Left, area.Width, PdfTextAlignment.Right);
                }

                area.Add(new LinkCommand(link, new PdfRectangle(area.Left + indent, area.Y - line.Height, area.Left + area.Width, area.Y), null, i, heading.Text));
                area.Advance(line.Height);
            }
        }

        area.Y -= Math.Min(_options.ParagraphSpacing, Math.Max(0, area.Available));
    }

    private void LayoutTable(FlowArea area, TableBlock table, StructNode parent, int depth)
    {
        var node = parent.Add("Table");
        var head = table.HeaderRowCount > 0 ? node.Add("THead") : null;
        var body = table.HeaderRowCount < table.RowCount ? node.Add("TBody") : null;
        var rows = new StructNode[table.RowCount];
        for (var r = 0; r < table.RowCount; r++)
        {
            rows[r] = (r < table.HeaderRowCount ? head! : body!).Add("TR");
        }

        var columnLeft = GetColumns(table, area.Width);

        // The content of each cell, laid out in its width
        var padding = table.CellPadding;
        var contents = new List<(TableCell Cell, StructNode Node, CellArea Content)>();
        foreach (var cell in table.Cells.OrderBy(cell => cell.Row).ThenBy(cell => cell.Column))
        {
            var cellNode = rows[cell.Row].Add(cell.IsHeader ? "TH" : "TD");
            if (cell.IsHeader)
            {
                cellNode.Attributes.Add(("Table", "Scope", PdfName.Create("Column")));
            }

            if (cell.RowSpan > 1)
            {
                cellNode.Attributes.Add(("Table", "RowSpan", PdfInteger.Get(cell.RowSpan)));
            }

            if (cell.ColumnSpan > 1)
            {
                cellNode.Attributes.Add(("Table", "ColSpan", PdfInteger.Get(cell.ColumnSpan)));
            }

            contents.Add((cell, cellNode, LayoutCell(table, cell, cellNode, columnLeft, area.FullHeight, depth)));
        }

        var heights = GetRowHeights(contents, table.RowCount, padding);
        var cellsByRow = GetCellsByRow(contents, table.RowCount);
        var groups = GetRowGroups(table, table.RowCount);

        var headerHeight = Sum(heights, 0, table.HeaderRowCount);
        var page = -1;
        if (area.CanBreak && table.HeaderRowCount > 0)
        {
            // The header rows are not left alone at the bottom of a page: they stay with the first row, or with its first line
            // when it is split
            var startHeight = GetFirstRowsHeight(table, groups, cellsByRow, heights);
            if (startHeight > area.Available && area.FindBreaks(startHeight) == 0)
            {
                startHeight = headerHeight + (2 * padding) + (_options.FontSize * _options.LineHeight);
            }

            if (startHeight <= area.Available || area.FindBreaks(startHeight) > 0)
            {
                area.EnsureSpace(startHeight);
            }
        }

        foreach (var (start, end) in groups)
        {
            var groupHeight = Sum(heights, start, end);

            // The bottom of a column can leave out the space after the content of the cells
            var contentHeight = GetContentHeight(cellsByRow, heights, start, end, padding);

            // A group taller than the rest of the column and than the next ones is split between them
            if (area.CanBreak && contentHeight > area.Available && area.FindBreaks(contentHeight) == 0)
            {
                LayoutSplitRows(area, table, cellsByRow, heights, columnLeft, start, end, depth);
                page = area.PageIndex;
                continue;
            }

            // The first row stays below the header rows, or below the heading of the table, when its content fits
            var isFirstRow = start == table.HeaderRowCount && contentHeight <= area.Available;
            if (!isFirstRow)
            {
                area.EnsureSpace(groupHeight, contentHeight);
            }

            // The header rows again, at the top of the next page, as an artifact, when the group fits below them: a group
            // that fits a page but not below the header is drawn alone, rather than beyond the margin
            if (page >= 0 && area.PageIndex != page && table.HeaderRowCount > 0 && start >= table.HeaderRowCount && headerHeight + groupHeight <= area.Available)
            {
                DrawRows(area, table, cellsByRow, heights, columnLeft, 0, table.HeaderRowCount, asArtifact: true);
                area.Advance(headerHeight);
            }

            // A group that fits the column only without the space after its content ends at the bottom of the column
            var rowHeights = heights;
            if (area.CanBreak && groupHeight > area.Available)
            {
                rowHeights = (double[])heights.Clone();
                rowHeights[end - 1] -= Math.Min(groupHeight - area.Available, groupHeight - contentHeight);
                groupHeight = Sum(rowHeights, start, end);
            }

            page = area.PageIndex;
            DrawRows(area, table, cellsByRow, rowHeights, columnLeft, start, end, asArtifact: false);
            area.Advance(groupHeight);
        }

        area.Y -= Math.Min(_options.ParagraphSpacing, Math.Max(0, area.Available));
    }

    // The left of each column, in proportion to their weights, then the right of the last one
    private static double[] GetColumns(TableBlock table, double width)
    {
        var total = table.Weights.Sum();
        var columnLeft = new double[table.Weights.Length + 1];
        for (var c = 0; c < table.Weights.Length; c++)
        {
            columnLeft[c + 1] = columnLeft[c] + (width * table.Weights[c] / total);
        }

        return columnLeft;
    }

    // Lays out the content of a cell in its width, without breaks
    private CellArea LayoutCell(TableBlock table, TableCell cell, StructNode node, double[] columnLeft, double fullHeight, int depth)
    {
        var content = new CellArea(columnLeft[cell.Column + cell.ColumnSpan] - columnLeft[cell.Column] - (2 * table.CellPadding), fullHeight, cell.Alignment);
        LayoutBlocks(content, cell.Blocks, node, depth + 1);
        return content;
    }

    // The heights of the rows: the cells of one row, then the cells that span rows grow the last of them
    private static double[] GetRowHeights(List<(TableCell Cell, StructNode Node, CellArea Content)> contents, int rowCount, double padding)
    {
        var heights = new double[rowCount];
        foreach (var (cell, _, content) in contents.Where(c => c.Cell.RowSpan == 1))
        {
            heights[cell.Row] = Math.Max(heights[cell.Row], -content.Y + (2 * padding));
        }

        foreach (var (cell, _, content) in contents.Where(c => c.Cell.RowSpan > 1))
        {
            var spanned = heights.AsSpan(cell.Row, cell.RowSpan);
            var needed = -content.Y + (2 * padding);
            var sum = 0d;
            foreach (var height in spanned)
            {
                sum += height;
            }

            if (needed > sum)
            {
                spanned[^1] += needed - sum;
            }
        }

        return heights;
    }

    // The cells by row, so that each row is read once
    private static List<(TableCell Cell, StructNode Node, CellArea Content)>?[] GetCellsByRow(List<(TableCell Cell, StructNode Node, CellArea Content)> contents, int rowCount)
    {
        var result = new List<(TableCell Cell, StructNode Node, CellArea Content)>?[rowCount];
        foreach (var item in contents)
        {
            (result[item.Cell.Row] ??= []).Add(item);
        }

        return result;
    }

    // The groups of rows that stay on one page when they fit a column: a row and the rows its cells span. The groups that
    // start after a number of rows are left out
    private static List<(int Start, int End)> GetRowGroups(TableBlock table, int rowCount)
    {
        // The end of the rows spanned by the cells of each row
        var ends = new int[table.RowCount];
        foreach (var cell in table.Cells)
        {
            ends[cell.Row] = Math.Max(ends[cell.Row], cell.Row + cell.RowSpan);
        }

        var groups = new List<(int Start, int End)>();
        for (var r = 0; r < rowCount;)
        {
            var end = r + 1;
            for (var i = r; i < end; i++)
            {
                end = Math.Max(end, ends[i]);
            }

            groups.Add((r, end));
            r = end;
        }

        return groups;
    }

    // The height of a group of rows without the space after the content of the cells of its last row
    private static double GetContentHeight(List<(TableCell Cell, StructNode Node, CellArea Content)>?[] cellsByRow, double[] heights, int start, int end, double padding)
    {
        var contentHeight = Sum(heights, start, end - 1);
        var rowOffset = 0d;
        for (var row = start; row < end; row++)
        {
            foreach (var (cell, _, content) in cellsByRow[row] ?? [])
            {
                if (cell.Row + cell.RowSpan == end)
                {
                    contentHeight = Math.Max(contentHeight, rowOffset + (2 * padding) - content.ContentBottom);
                }
            }

            rowOffset += heights[row];
        }

        return contentHeight;
    }

    // The height of the header rows and of the first group of rows after them
    private static double GetFirstRowsHeight(TableBlock table, List<(int Start, int End)> groups, List<(TableCell Cell, StructNode Node, CellArea Content)>?[] cellsByRow, double[] heights)
    {
        // The height is compared before the rows are placed one by one: the tolerance keeps them together when they fill a page
        const double Tolerance = 1e-6;
        var (start, end) = groups.Find(group => group.End > table.HeaderRowCount || group.End == table.RowCount);
        return Sum(heights, 0, start) + GetContentHeight(cellsByRow, heights, start, end, table.CellPadding) + Tolerance;
    }

    /// <summary>Gets the height of the rows a table starts with: its header rows and the first row after them, or its first line when they do not fit a page.</summary>
    private double MeasureFirstRows(TableBlock table, double width, double fullHeight, int depth)
    {
        var columnLeft = GetColumns(table, width);
        var groups = GetRowGroups(table, Math.Min(table.HeaderRowCount + 1, table.RowCount));
        var rowCount = groups[^1].End;

        // The content is laid out for its height only: its structure elements are not those of the document
        var node = new StructNode("Table", parent: null);
        var contents = new List<(TableCell Cell, StructNode Node, CellArea Content)>();
        foreach (var cell in table.Cells)
        {
            if (cell.Row < rowCount)
            {
                contents.Add((cell, node, LayoutCell(table, cell, node, columnLeft, fullHeight, depth)));
            }
        }

        var heights = GetRowHeights(contents, rowCount, table.CellPadding);
        var height = GetFirstRowsHeight(table, groups, GetCellsByRow(contents, rowCount), heights);
        return height <= fullHeight ? height : Sum(heights, 0, Math.Min(table.HeaderRowCount, rowCount)) + (2 * table.CellPadding) + (_options.FontSize * _options.LineHeight);
    }

    private static double Sum(double[] values, int start, int end)
    {
        var sum = 0d;
        for (var i = start; i < end; i++)
        {
            sum += values[i];
        }

        return sum;
    }

    /// <summary>Records a heading: its page and place, or, in a cell, its place in the cell until the cell is placed.</summary>
    private void AddHeading(FlowArea area, int level, string text, double top)
    {
        switch (area)
        {
            case CellArea cell:
                cell.Headings.Add((level, text, top, cell.PartIndex));
                break;
            case { PageIndex: >= 0 }:
                Headings.Add(new PlacedHeading(level, text, area.PageIndex, top));
                break;
        }
    }

    /// <summary>Draws rows of a table at the top of the area: the backgrounds and borders as artifacts, and the content of the cells.</summary>
    private void DrawRows(FlowArea area, TableBlock table, List<(TableCell Cell, StructNode Node, CellArea Content)>?[] cellsByRow, double[] heights, double[] columnLeft, int start, int end, bool asArtifact)
    {
        // The tops of the rows of the group
        var rowTop = new double[end - start + 1];
        rowTop[0] = area.Y;
        for (var r = start; r < end; r++)
        {
            rowTop[r - start + 1] = rowTop[r - start] - heights[r];
        }

        for (var row = start; row < end; row++)
        {
            foreach (var (cell, _, content) in cellsByRow[row] ?? [])
            {
                DrawCell(area, table, cell, content, part: 0, new PdfRectangle(area.Left + columnLeft[cell.Column], rowTop[Math.Min(end, cell.Row + cell.RowSpan) - start], area.Left + columnLeft[cell.Column + cell.ColumnSpan], rowTop[cell.Row - start]), asArtifact);
            }
        }
    }

    /// <summary>
    /// Lays out and draws a group of rows taller than a column (a row and the rows its cells span), split between columns
    /// and pages as the browsers do: the content of its cells is laid out again in the parts of the columns, from where
    /// the group starts, below the header rows repeated at the top of the next pages, and each part of a cell is drawn
    /// with its background, its borders and its padding.
    /// </summary>
    private void LayoutSplitRows(FlowArea area, TableBlock table, List<(TableCell Cell, StructNode Node, CellArea Content)>?[] cellsByRow, double[] heights, double[] columnLeft, int start, int end, int depth)
    {
        var padding = table.CellPadding;
        var headerHeight = Sum(heights, 0, table.HeaderRowCount);
        var repeatHeader = table.HeaderRowCount > 0 && start >= table.HeaderRowCount;

        // The parts of the group: the rest of the column, then the next columns, below the header rows at the top of the
        // pages when they leave at least half of the page to the rows
        var parts = new List<(double Height, bool Header)>();
        (double Height, bool Header) GetPart(int index)
        {
            while (parts.Count <= index)
            {
                var (height, newPage) = area.PeekBreaks(parts.Count);
                var header = parts.Count > 0 && newPage && repeatHeader && headerHeight <= height / 2;
                parts.Add((header ? height - headerHeight : height, header));
            }

            return parts[index];
        }

        // An image of a cell is scaled down to fit a part
        var fullHeight = Math.Max(1, Math.Min(GetPart(1).Height, area.FullHeight - (repeatHeader ? headerHeight : 0)) - (2 * padding));

        // The tops of the rows, as a part and a distance from its top: each row starts below the cells that end above it
        var rowTop = new (int Part, double Y)[end - start + 1];
        var placed = new List<(TableCell Cell, CellArea Content)>();
        var ending = new List<(TableCell Cell, CellArea Content)>?[end - start];
        var position = (Part: 0, Y: 0d);
        for (var row = start; row < end; row++)
        {
            var cells = new List<(TableCell Cell, CellArea Content)>();
            foreach (var (cell, node, _) in cellsByRow[row] ?? [])
            {
                // The content of the cell is laid out again: its structure elements too
                node.Children.Clear();
                var top = position;
                var width = columnLeft[cell.Column + cell.ColumnSpan] - columnLeft[cell.Column] - (2 * padding);
                var content = new CellArea(width, fullHeight, cell.Alignment, part => (part == 0 ? GetPart(top.Part).Height - top.Y : GetPart(top.Part + part).Height) - (2 * padding), atTop: top.Y == 0 && (top.Part > 0 || area.AtTop));
                LayoutBlocks(content, cell.Blocks, node, depth + 1);
                cells.Add((cell, content));
            }

            // A row none of whose cells holds a line in the rest of the part starts in the next part: the rows above it
            // extend to the bottom of the part
            if (cells.TrueForAll(item => item.Content.Parts[0].Count == 0) && cells.Exists(item => item.Content.Parts.Count > 1))
            {
                position = (position.Part + 1, 0);
                foreach (var (_, content) in cells.Where(item => item.Content.Parts.Count > 1))
                {
                    content.Parts.RemoveAt(0);
                    for (var i = 0; i < content.Headings.Count; i++)
                    {
                        content.Headings[i] = content.Headings[i] with { Part = content.Headings[i].Part - 1 };
                    }
                }
            }

            rowTop[row - start] = position;
            placed.AddRange(cells);
            foreach (var item in cells)
            {
                (ending[item.Cell.Row + item.Cell.RowSpan - 1 - start] ??= []).Add(item);
            }

            // The bottom of the row: the lowest of the cells that end in it
            var bottom = position;
            foreach (var (cell, content) in ending[row - start] ?? [])
            {
                var top = rowTop[cell.Row - start];
                var last = content.Parts.Count - 1;
                // The padding of an empty cell at the bottom of a part does not go beyond it
                var cellBottom = (Part: top.Part + last, Y: (last == 0 ? top.Y : 0) + (2 * padding) - content.Y);
                cellBottom.Y = Math.Min(cellBottom.Y, Math.Max(GetPart(cellBottom.Part).Height, cellBottom.Part == top.Part ? top.Y : 0));
                if (cellBottom.Part > bottom.Part || (cellBottom.Part == bottom.Part && cellBottom.Y > bottom.Y))
                {
                    bottom = cellBottom;
                }
            }

            position = bottom;
        }

        rowTop[^1] = position;
        var lastPart = position.Part;
        if (lastPart > 0 && position.Y <= 0)
        {
            lastPart--;
        }

        GetPart(lastPart);
        for (var part = 0; part <= lastPart; part++)
        {
            if (part > 0)
            {
                area.Break();
                if (parts[part].Header)
                {
                    DrawRows(area, table, cellsByRow, heights, columnLeft, 0, table.HeaderRowCount, asArtifact: true);
                    area.Advance(headerHeight);
                }
            }

            var partTop = area.Y;
            foreach (var (cell, content) in placed)
            {
                var top = rowTop[cell.Row - start];
                var bottom = rowTop[cell.Row + cell.RowSpan - start];
                if (part < top.Part || part > bottom.Part)
                    continue;

                var segmentTop = part == top.Part ? top.Y : 0;
                var segmentBottom = part == bottom.Part ? bottom.Y : parts[part].Height;
                if (part > top.Part && segmentBottom <= segmentTop)
                    continue;

                var rectangle = new PdfRectangle(area.Left + columnLeft[cell.Column], partTop - segmentBottom, area.Left + columnLeft[cell.Column + cell.ColumnSpan], partTop - segmentTop);
                DrawCell(area, table, cell, content, part - top.Part, rectangle, asArtifact: false);
            }

            area.Advance(part == position.Part ? position.Y : parts[part].Height);
        }
    }

    private void DrawCell(FlowArea area, TableBlock table, TableCell cell, CellArea content, int part, PdfRectangle rectangle, bool asArtifact)
    {
        if (cell.IsHeader && table.HeaderBackground is { } background)
        {
            area.Add(new FillCommand(null, rectangle, background));
        }

        if (part < content.Parts.Count)
        {
            foreach (var command in content.Parts[part])
            {
                // An artifact has no structure element, which the annotation of a link needs in a tagged document (ISO 14289-1,
                // 7.18.5): the links of the header rows are those of the first page of the table
                if (asArtifact && _options.Tagged && command is LinkCommand)
                    continue;

                var placed = command.Translate(rectangle.Left + table.CellPadding, rectangle.Top - table.CellPadding);
                area.Add(asArtifact ? placed with { Node = null } : placed);
            }
        }

        // The headings of the cell are where the cell is: the outline and the table of contents link to them
        if (!asArtifact)
        {
            foreach (var (level, text, top, headingPart) in content.Headings)
            {
                if (headingPart == part)
                {
                    AddHeading(area, level, text, top + rectangle.Top - table.CellPadding);
                }
            }
        }

        if (table.BorderWidth > 0)
        {
            area.Add(new LineCommand(null, rectangle.Left, rectangle.Top, rectangle.Right, rectangle.Top, table.BorderWidth, table.BorderColor));
            area.Add(new LineCommand(null, rectangle.Left, rectangle.Bottom, rectangle.Right, rectangle.Bottom, table.BorderWidth, table.BorderColor));
            area.Add(new LineCommand(null, rectangle.Left, rectangle.Bottom, rectangle.Left, rectangle.Top, table.BorderWidth, table.BorderColor));
            area.Add(new LineCommand(null, rectangle.Right, rectangle.Bottom, rectangle.Right, rectangle.Top, table.BorderWidth, table.BorderColor));
        }
    }

    private PdfDocument Write()
    {
        var document = new PdfDocument();
        if (_options.Title is { } title)
        {
            document.Information.Title = title;
        }

        if (_options.Language is { } language)
        {
            document.Language = language;
        }

        var pages = new List<PdfPage>();
        foreach (var _ in Pages.Pages)
        {
            pages.Add(document.Pages.Add(_options.PageSize));
        }

        if (_options.Tagged)
        {
            CreateElements(document.StructureTree.AddElement(Root.Type), Root, depth: 0);
        }

        for (var i = 0; i < pages.Count; i++)
        {
            WritePage(pages, i);
        }

        if (_options.CreateOutline)
        {
            WriteOutline(document, pages);
        }

        return document;
    }

    private static void CreateElements(PdfStructureElement element, StructNode node, int depth)
    {
        node.Element = element;
        if (node.AlternateDescription is { } alternate)
        {
            element.AlternateDescription = alternate;
        }

        foreach (var (owner, name, value) in node.Attributes)
        {
            element.SetAttribute(owner, name, value);
        }

        if (depth > MaxDepth * 8)
            return;

        foreach (var child in node.Children)
        {
            // A link is in the text of its paragraph: it is added to the paragraph when its text is written, so that the
            // kids of the paragraph are in reading order (14.7.2)
            if (child.Type != "Link")
            {
                CreateElements(element.AddElement(child.Type), child, depth + 1);
            }
        }
    }

    /// <summary>Gets the element of a node: a link gets its element the first time its content is written.</summary>
    private static PdfStructureElement? GetElement(StructNode? node)
    {
        if (node is null)
            return null;

        if (node.Element is null && node.Type == "Link" && node.Parent?.Element is { } parent)
        {
            node.Element = parent.AddElement(node.Type);
        }

        return node.Element;
    }

    private void WritePage(List<PdfPage> pages, int index)
    {
        var page = pages[index];
        var builder = page.CreateContentBuilder();
        var tagged = _options.Tagged;
        foreach (var command in Pages.Pages[index])
        {
            if (command is LinkCommand link)
            {
                var annotation = link.Uri is { } uri
                    ? page.Annotations.AddLink(link.Rectangle, uri)
                    : Headings.Count > link.HeadingIndex && link.HeadingIndex >= 0
                        ? page.Annotations.AddLink(link.Rectangle, PdfDestination.Xyz(pages[Headings[link.HeadingIndex].PageIndex], left: null, top: Headings[link.HeadingIndex].Top))
                        : null;
                if (annotation is not null)
                {
                    annotation.Contents = link.Text;
                    if (tagged && GetElement(link.Node) is { } element)
                    {
                        element.AddAnnotation(annotation);
                    }
                }

                continue;
            }

            if (tagged)
            {
                if (GetElement(command.Node) is { } element)
                {
                    builder.BeginStructureElement(element);
                }
                else
                {
                    builder.BeginArtifact(PdfArtifactType.Layout);
                }
            }

            switch (command)
            {
                case TextCommand text:
                    builder.SetFillColor(text.Color);
                    TextCommand.Draw(builder, text.Text, text.Font, text.Size, text.X, text.Y, text.Shaped, text.ActualText);
                    break;
                case LineCommand line:
                    builder.SetStrokeColor(line.Color).SetLineWidth(line.Width).MoveTo(line.X1, line.Y1).LineTo(line.X2, line.Y2).Stroke();
                    break;
                case FillCommand fill:
                    builder.SetFillColor(fill.Color).Rectangle(fill.Rectangle).Fill();
                    break;
                case ImageCommand image:
                    builder.DrawImage(image.Image, image.Rectangle.Left, image.Rectangle.Bottom, image.Rectangle.Width, image.Rectangle.Height);
                    if (command.Node?.Element is { } figure)
                    {
                        figure.SetAttribute("Layout", "BBox", image.Rectangle.ToArray());
                    }

                    break;
                case DrawingCommand drawing:
                    var drawingElement = tagged ? command.Node?.Element : null;
                    builder.SaveGraphicsState();
                    drawing.Draw(new PdfFlowDrawingContext(page, builder, drawing.Rectangle, drawing.Scale, drawingElement));
                    builder.RestoreGraphicsState();
                    drawingElement?.SetAttribute("Layout", "BBox", drawing.Rectangle.ToArray());
                    break;
            }

            if (tagged)
            {
                builder.EndMarkedContent();
            }
        }

        WriteMargins(builder, index, pages.Count, tagged);
        builder.Complete();
    }

    /// <summary>Writes the header and the footer of a page, centered in its margins, as pagination artifacts.</summary>
    private void WriteMargins(PdfContentBuilder builder, int index, int count, bool tagged)
    {
        foreach (var (format, isHeader) in new[] { (_options.Header, true), (_options.Footer, false) })
        {
            if (format?.Invoke(index + 1, count) is not { Length: > 0 } text)
                continue;

            var line = CreateLine(text, _options.FontSize * 0.9);
            if (line.Fragments.Count == 0)
                continue;

            var positions = FlowLine.GetPositions(line.Fragments, (_options.PageSize.Width - line.Width) / 2, spaceExtra: 0);
            var y = isHeader ? _options.PageSize.Height - (_options.MarginTop / 2) : _options.MarginBottom / 2;
            if (tagged)
            {
                builder.BeginArtifact(PdfArtifactType.Pagination);
            }

            builder.SetFillColor(_options.TextColor);
            for (var i = 0; i < positions.Length; i++)
            {
                var fragment = line.Fragments[i];
                TextCommand.Draw(builder, fragment.ShownText, fragment.Font, fragment.Size, positions[i], y, fragment.Shaped, fragment.ActualText);
            }
            if (tagged)
            {
                builder.EndMarkedContent();
            }
        }
    }

    private void WriteOutline(PdfDocument document, List<PdfPage> pages)
    {
        var stack = new List<(int Level, PdfOutlineCollection Children)> { (0, document.Outlines) };
        foreach (var heading in Headings)
        {
            while (stack.Count > 1 && stack[^1].Level >= heading.Level)
            {
                stack.RemoveAt(stack.Count - 1);
            }

            var item = stack[^1].Children.Add(heading.Text, PdfDestination.Xyz(pages[heading.PageIndex], left: null, top: heading.Top));
            stack.Add((heading.Level, item.Children));
        }
    }
}
