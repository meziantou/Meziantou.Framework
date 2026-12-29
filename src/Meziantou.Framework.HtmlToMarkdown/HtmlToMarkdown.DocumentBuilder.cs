using System.Runtime.InteropServices;
using Meziantou.Framework.WebPlatform.Dom;

namespace Meziantou.Framework;

public static partial class HtmlToMarkdown
{
    /// <summary>
    /// Reads the descendants of a node into blocks. The traversal is iterative, so that deeply nested documents cannot
    /// overflow the call stack, and visits each node once.
    /// </summary>
    private sealed class DocumentBuilder
    {
        /// <summary>
        /// The number of block quotes, lists and definitions that a block can be nested in. Each line is written with the
        /// markers of all its containers, so the output would grow with the square of the depth. The Markdown parsers have
        /// a limit too: 128 blocks in Meziantou.Framework.Markdown, where a list and its item are two blocks.
        /// </summary>
        private const int MaximumContainerDepth = 64;

        // The wrappers that are open are written again in each paragraph, so their number multiplies the size of the output
        private const int MaximumWrapperDepth = 16;

        private readonly HtmlToMarkdownOptions _options;
        private readonly WhiteSpaceResolver _whiteSpace;
        private readonly Node _root;
        private readonly List<Block> _blocks = [];
        private readonly Stack<Frame> _frames = new();
        private readonly List<InlineWrapper> _wrappers = [];

        // The content of the paragraph, the heading or the term that is open
        private List<InlineToken>? _inline;
        private bool _inlineHasContent;
        private Context _context;

        public DocumentBuilder(HtmlToMarkdownOptions options, Node root)
        {
            _options = options;
            _root = root;
            _whiteSpace = new WhiteSpaceResolver(options, root);
            _context.Blocks = _blocks;
            _context.CanWriteCodeBlocks = true;
        }

        public List<Block> Build()
        {
            var node = _root.FirstChild;
            while (true)
            {
                if (node is null)
                {
                    if (_frames.Count == 0)
                        break;

                    var frame = _frames.Pop();
                    Exit(frame);
                    node = frame.Element.NextSibling;
                }
                else
                {
                    node = Enter(node) ? node.FirstChild : node.NextSibling;
                }
            }

            EndParagraph();
            return _blocks;
        }

        /// <summary>Reads a node. Returns <see langword="true"/> when its children have to be read: a frame is then pushed.</summary>
        private bool Enter(Node node)
        {
            if (node is Text text)
            {
                AddText(text);
                return false;
            }

            if (node is not Element element || IsStrippedElement(element))
                return false;

            // A list is loose when one of its items holds a block other than a list
            if (_context.ItemElement is not null && element.ParentElement == _context.ItemElement && element.LocalName is not ("ul" or "ol") && IsBlockElement(element))
                _context.ItemList!.IsLoose = true;

            switch (element.LocalName)
            {
                case "h1" or "h2" or "h3" or "h4" or "h5" or "h6":
                    return EnterHeading(element);

                case "blockquote":
                    return EnterBlockquote(element);

                case "pre":
                    AddPre(element);
                    return false;

                case "ul" or "ol":
                    return EnterList(element);

                case "li" when _context is { List: not null, IsSingleBlock: false }:
                    return EnterListItem(element);

                case "hr":
                    SeparateBlocks();
                    MarkCellBlock();
                    if (!_context.IsSingleBlock && _context.Cell is null)
                        AddBlock(new ThematicBreak());

                    return false;

                case "table":
                    return EnterTable(element);

                case "thead" or "tbody" or "tfoot" when _context.Table is { } table && element.ParentElement == table.Element:
                    _frames.Push(new Frame(element, FrameKind.Block, _context));
                    _context.RowGroup = table.AddGroup(element.LocalName);
                    _context.RowGroupElement = element;
                    return true;

                case "caption" when element.ParentElement?.LocalName is "table":
                    return EnterBlock(element);

                case "col" or "colgroup" when element.ParentElement?.LocalName is "table" or "colgroup":
                    return false;

                case "tr" when _context.Table is { } table && (element.ParentElement == table.Element || element.ParentElement == _context.RowGroupElement):
                    _frames.Push(new Frame(element, FrameKind.Block, _context));
                    _context.Row = new TableRow(element);
                    (_context.RowGroup ?? table.GetDirectRows()).Add(_context.Row);
                    return true;

                case "td" or "th" when _context.Row is { } row && element.ParentElement == row.Element:
                    return EnterTableCell(element, row);

                // A cell that is not written in a pipe table, such as the ones of a table nested in a cell
                case "td" or "th":
                    AddSpace();
                    return EnterInline(element);

                case "dl":
                    return EnterDefinitionList(element);

                case "dt" when CanWriteDefinitionList:
                    EndParagraph();
                    _frames.Push(new Frame(element, FrameKind.Term, _context));
                    StartSingleLine();
                    return true;

                case "dd" when CanWriteDefinitionList:
                    return EnterDefinition(element);

                case "strong" or "b":
                    return EnterFormat(element, InlineFormat.Strong);

                case "em" or "i":
                    return EnterFormat(element, InlineFormat.Emphasis);

                case "del" or "s" or "strike":
                    return EnterFormat(element, InlineFormat.Strikethrough);

                case "code":
                    AddCodeSpan(element);
                    return false;

                case "a":
                    return EnterLink(element);

                case "img":
                    AddMarkdown(ConvertImage(element, isInTableCell: _context.Cell is not null));
                    return false;

                case "br":
                    AddLineBreak();
                    return false;

                case "input":
                    AddInput(element);
                    return false;

                case "span":
                    return EnterInline(element);

                case "sub":
                    return _options.SubscriptStyle switch
                    {
                        SubscriptStyle.Html => EnterWrapper(element, marker: null),
                        SubscriptStyle.Tilde => EnterWrapper(element, marker: '~'),
                        SubscriptStyle.Text => EnterInline(element),
                        _ => EnterUnknownElement(element),
                    };

                case "sup":
                    return _options.SuperscriptStyle switch
                    {
                        SuperscriptStyle.Html => EnterWrapper(element, marker: null),
                        SuperscriptStyle.Caret => EnterWrapper(element, marker: '^'),
                        SuperscriptStyle.Text => EnterInline(element),
                        _ => EnterUnknownElement(element),
                    };

                case "u":
                    return _options.UnderlineStyle switch
                    {
                        UnderlineStyle.Html => EnterWrapper(element, marker: null),
                        UnderlineStyle.PlusSigns => EnterFormat(element, InlineFormat.Underline),
                        UnderlineStyle.Text => EnterInline(element),
                        _ => EnterUnknownElement(element),
                    };

                case "kbd":
                    if (_options.KeyboardStyle is KeyboardStyle.CodeSpan)
                    {
                        AddCodeSpan(element);
                        return false;
                    }

                    return _options.KeyboardStyle switch
                    {
                        KeyboardStyle.Html => EnterWrapper(element, marker: null),
                        KeyboardStyle.Text => EnterInline(element),
                        _ => EnterUnknownElement(element),
                    };

                case "video" or "audio" or "iframe":
                    switch (_options.EmbeddedContentStyle)
                    {
                        case EmbeddedContentStyle.Html:
                            AddRawHtml(element);
                            return false;

                        case EmbeddedContentStyle.Link:
                            AddMarkdown(ConvertEmbeddedContentToLink(element, _options, isInTableCell: _context.Cell is not null));
                            return false;

                        case EmbeddedContentStyle.Remove:
                            return false;

                        default:
                            return EnterUnknownElement(element);
                    }

                default:
                    return IsBlockElement(element) ? EnterBlock(element) : EnterUnknownElement(element);
            }
        }

        private void Exit(Frame frame)
        {
            switch (frame.Kind)
            {
                case FrameKind.Inline:
                    break;

                case FrameKind.Block:
                    SeparateBlocks();
                    break;

                case FrameKind.Heading:
                    if (EndSingleLine() is { } heading)
                    {
                        _context = frame.Context;
                        AddBlock(new Heading(frame.Element.LocalName[1] - '0', heading));
                    }

                    break;

                case FrameKind.Term:
                    if (EndSingleLine() is { } term)
                    {
                        _context = frame.Context;
                        AddBlock(new Term(term));
                    }

                    break;

                case FrameKind.Container:
                    EndParagraph();
                    _context = frame.Context;
                    if (frame.Block is Quote { Children.Count: > 0 } or ListBlock { Items.Count: > 0 } or Definition { Children.Count: > 0 })
                        AddBlock(frame.Block);

                    break;

                case FrameKind.Table:
                    EndParagraph();
                    var table = _context.Table!;
                    _context = frame.Context;
                    AddTable(table);
                    break;

                case FrameKind.Link:
                    ExitLink(frame);
                    break;

                case FrameKind.Wrapper:
                    var wrapper = _wrappers[^1];
                    _wrappers.RemoveAt(_wrappers.Count - 1);
                    _inline?.Add(new InlineToken(InlineTokenKind.WrapperEnd, wrapper.Style, Wrapper: wrapper));
                    break;
            }

            _context = frame.Context;
        }

        // =====================================================================
        // Blocks
        // =====================================================================

        private bool EnterBlock(Element element)
        {
            SeparateBlocks();
            _frames.Push(new Frame(element, FrameKind.Block, _context));
            return true;
        }

        private bool EnterHeading(Element element)
        {
            MarkCellBlock();

            // Markdown has no headings in a link, a term or a table cell: the text of the heading is written there
            if (_context.IsSingleBlock || _context.Cell is not null)
                return EnterBlock(element);

            EndParagraph();
            _frames.Push(new Frame(element, FrameKind.Heading, _context));
            StartSingleLine();
            return true;
        }

        private bool EnterBlockquote(Element element)
        {
            MarkCellBlock();
            if (!CanWriteContainer || _context.Cell is not null)
                return EnterBlock(element);

            EndParagraph();
            var quote = new Quote();
            EnterContainer(element, quote, quote.Children);
            return true;
        }

        private bool EnterList(Element element)
        {
            MarkCellBlock();

            // The items of a list that is too deep and directly in another list are items of that list, whose blocks can
            // only be written in items
            if (!CanWriteContainer)
                return EnterBlock(element);

            EndParagraph();
            var list = new ListBlock(isOrdered: element.LocalName is "ol");
            if (list.IsOrdered)
                list.NextNumber = ParseListNumber(element.GetAttribute("start")) ?? 1;

            EnterContainer(element, list, children: null);
            _context.List = list;
            return true;
        }

        private bool EnterListItem(Element element)
        {
            EndParagraph();
            _frames.Push(new Frame(element, FrameKind.Block, _context));
            var list = _context.List!;
            var item = list.AddItem(list.IsOrdered ? ParseListNumber(element.GetAttribute("value")) : null);
            _context.LeaveList();
            _context.Blocks = item.Children;
            _context.ItemElement = element;
            _context.ItemList = list;
            return true;
        }

        private bool CanWriteDefinitionList => _context is { IsInDefinitionList: true, IsSingleBlock: false, Cell: null };

        private bool EnterDefinitionList(Element element)
        {
            MarkCellBlock();
            EnterBlock(element);

            // The terms and the definitions of a list that is directly in a ul or an ol are in the same item
            if (_context is { List: not null, IsSingleBlock: false })
            {
                _context.Blocks = _context.List.AddItem().Children;
                _context.LeaveList();
            }

            _context.IsInDefinitionList = true;
            return true;
        }

        private bool EnterDefinition(Element element)
        {
            EndParagraph();

            // The marker of a definition is only read after a term or another definition
            if (!CanWriteContainer || _context.Blocks.Count == 0 || _context.Blocks[^1] is not (Term or Definition))
            {
                EnterBlock(element);
                _context.IsInDefinitionList = false;
                return true;
            }

            var definition = new Definition();
            EnterContainer(element, definition, definition.Children);
            _context.CanWriteCodeBlocks = false;
            return true;
        }

        private bool CanWriteContainer => !_context.IsSingleBlock && _context.Depth < MaximumContainerDepth;

        private void EnterContainer(Element element, Block block, List<Block>? children)
        {
            _frames.Push(new Frame(element, FrameKind.Container, _context, block));
            _context.LeaveList();
            _context.Blocks = children!;
            _context.Depth++;
            _context.IsInDefinitionList = false;
            _context.ItemElement = null;
        }

        private void AddPre(Element pre)
        {
            MarkCellBlock();
            SeparateBlocks();

            // Only take the content from <code> when it is the sole significant child of the
            // <pre>. QuerySelector matches any descendant, so using it unconditionally would
            // silently drop everything around the match. The language may still come from a
            // nested <code>, because a wrong language annotation costs less than lost content.
            var contentElement = GetSingleSignificantChild(pre) is Element { LocalName: "code" } soleCodeChild ? soleCodeChild : pre;

            // A CR is a line ending in Markdown: the prefixes of the container blocks must be written on its line too
            var content = NormalizeLineEndings(GetCodeText(contentElement));
            if (_context.CanWriteCodeBlocks && !_context.IsSingleBlock)
            {
                AddBlock(new CodeBlock(content.TrimEnd('\n'), ExtractLanguage(pre.QuerySelector("code")) ?? ExtractLanguage(pre)));
                return;
            }

            // A code block would be written in a line of text, or where its lines could be read as Markdown or raw HTML:
            // each line is a code span. The empty lines are removed, because two consecutive line breaks would end the
            // paragraph.
            var isFirst = true;
            foreach (var line in content.Split('\n'))
            {
                if (string.IsNullOrWhiteSpace(line))
                    continue;

                if (!isFirst)
                {
                    if (_context.IsSingleBlock)
                    {
                        AddSpace();
                    }
                    else
                    {
                        AddLineBreak();
                    }
                }

                isFirst = false;
                AddCodeSpan(line);
            }

            SeparateBlocks();
        }

        /// <summary>
        /// Adds a block next to the other blocks of its parent. In a list, a block that is not in an item gets an item, but
        /// a list, which is a sublist of the previous item: <c>&lt;ul&gt;&lt;li&gt;a&lt;/li&gt;&lt;ul&gt;…</c> is what the
        /// rich text editors write.
        /// </summary>
        private void AddBlock(Block block)
        {
            if (_context.List is not { } list)
            {
                _context.Blocks.Add(block);
            }
            else if (block is ListBlock && list.Items.Count > 0)
            {
                list.Items[^1].Children.Add(block);
            }
            else
            {
                list.AddItem().Children.Add(block);
            }
        }

        // =====================================================================
        // Tables
        // =====================================================================

        private bool EnterTable(Element element)
        {
            MarkCellBlock();

            // Markdown has no tables in these: the cells of a row are separated by spaces
            if (_context.IsSingleBlock || _context.Cell is not null)
            {
                EnterBlock(element);
                _context.LeaveTable();
                return true;
            }

            EndParagraph();
            _frames.Push(new Frame(element, FrameKind.Table, _context));
            var table = new TableBuilder(element);
            _context.LeaveList();
            _context.LeaveTable();
            _context.Table = table;
            _context.IsInDefinitionList = false;
            _context.ItemElement = null;

            // The caption, which is the only content of a table that is not in a cell, is written before the table
            _context.Blocks = table.Caption;
            return true;
        }

        private bool EnterTableCell(Element element, TableRow row)
        {
            EndParagraph();
            _frames.Push(new Frame(element, FrameKind.Block, _context));
            var cell = new TableRowCell(element);
            row.Cells.Add(cell);
            _context.LeaveTable();
            _context.Blocks = cell.Children;
            _context.Cell = cell;
            _context.CanWriteCodeBlocks = false;
            return true;
        }

        private void AddTable(TableBuilder table)
        {
            var groups = table.GetGroups();
            if (_options.ComplexTableHandling is ComplexTableHandling.Html && IsComplexTable(table, groups))
            {
                AddBlock(new RawHtmlBlock(GetRawHtml(table.Element, RawHtmlContext.HtmlBlock)));
                return;
            }

            // The caption and the table are in the same item when the table is directly in a list
            var hasCells = groups.Exists(group => group.Exists(row => row.Cells.Count > 0));
            if (table.Caption.Count == 0 && !hasCells)
                return;

            var target = _context.List is { } list ? list.AddItem().Children : _context.Blocks;
            target.AddRange(table.Caption);
            if (hasCells)
                target.Add(new Table(groups));
        }

        private bool IsComplexTable(TableBuilder table, List<List<TableRow>> groups)
        {
            if (table.HeaderRowCount > 1)
                return true;

            foreach (var group in groups)
            {
                for (var i = 0; i < group.Count; i++)
                {
                    foreach (var cell in group[i].Cells)
                    {
                        if (cell.HasBlocks || cell.Children.Count > 1)
                            return true;

                        if (_options.TableSpanHandling is TableSpanHandling.Ignore)
                        {
                            var (colSpan, rowSpan) = GetSpans(cell.Element, group.Count - i);
                            if (colSpan > 1 || rowSpan > 1)
                                return true;
                        }
                    }
                }
            }

            return false;
        }

        // Records that the table cell holds a block that a pipe table cannot write
        private void MarkCellBlock()
        {
            if (_context.Cell is { } cell)
                cell.HasBlocks = true;
        }

        // =====================================================================
        // Paragraphs
        // =====================================================================

        /// <summary>
        /// Ends the paragraph that is open. In a content that is a single block, such as a link or a heading, a space
        /// separates the blocks instead.
        /// </summary>
        private void SeparateBlocks()
        {
            if (_context.IsSingleBlock)
            {
                if (_context.Link is { } link)
                    link.HasBlocks = true;

                AddSpace();
            }
            else
            {
                EndParagraph();
            }
        }

        private void EndParagraph()
        {
            if (EndInlineContent() is { } content)
                AddBlock(new Paragraph(content));
        }

        // A heading or a term is a single line: a line break would end the heading, or start another term
        private void StartSingleLine()
        {
            _context.IsSingleBlock = true;
            _context.IsSingleLine = true;
            _context.Link = null;
        }

        private List<InlineToken>? EndSingleLine() => EndInlineContent();

        private List<InlineToken>? EndInlineContent()
        {
            if (_inline is not { } content)
                return null;

            var hasContent = _inlineHasContent;
            for (var i = _wrappers.Count - 1; i >= 0; i--)
            {
                content.Add(new InlineToken(InlineTokenKind.WrapperEnd, _wrappers[i].Style, Wrapper: _wrappers[i]));
            }

            _inline = null;
            _inlineHasContent = false;
            return hasContent ? content : null;
        }

        /// <summary>
        /// Gets the content of the paragraph, and starts a paragraph when none is open. The elements that hold several blocks,
        /// such as <c>&lt;b&gt;&lt;p&gt;a&lt;/p&gt;&lt;p&gt;b&lt;/p&gt;&lt;/b&gt;</c>, are written in each of them.
        /// </summary>
        private List<InlineToken> GetInlineContent()
        {
            if (_inline is null)
            {
                _inline = [];
                foreach (var wrapper in _wrappers)
                {
                    _inline.Add(new InlineToken(InlineTokenKind.WrapperStart, wrapper.Style, Wrapper: wrapper));
                }
            }

            return _inline;
        }

        private void AddContent(InlineTokenKind kind, string text)
        {
            GetInlineContent().Add(new InlineToken(kind, _context.Style, text));
            _inlineHasContent = true;
        }

        // The spaces and the line breaks at the start of a paragraph render nothing
        private void AddSpace() => _inline?.Add(new InlineToken(InlineTokenKind.Space, _context.Style));

        private void AddLineBreak()
        {
            if (_context.IsSingleLine)
            {
                AddSpace();
            }
            else
            {
                _inline?.Add(new InlineToken(InlineTokenKind.LineBreak, _context.Style));
            }
        }

        private void AddMarkdown(string markdown)
        {
            if (markdown.Length > 0)
                AddContent(InlineTokenKind.Markdown, markdown);
        }

        private void AddCodeSpan(Element element) => AddCodeSpan(GetCodeText(element));

        private void AddCodeSpan(string content)
            => AddMarkdown(CanStartLinkReferenceDefinition(content) ? CreateCodeElement(content) : CreateCodeSpan(content, isInTableCell: _context.Cell is not null));

        // The link reference definitions are read before the code spans and the raw HTML: [`]:a`](x) is a definition, which
        // displays nothing
        private bool CanStartLinkReferenceDefinition(string markdown)
            => _context.Link is not null && markdown.Contains("]:", StringComparison.Ordinal);

        private void AddRawHtml(Element element)
        {
            var context = _context switch
            {
                { Cell: not null } => RawHtmlContext.TableCell,
                { IsSingleLine: true } => RawHtmlContext.SingleLine,
                _ => RawHtmlContext.Block,
            };
            var html = GetRawHtml(element, context, out var hasLineBreaks);
            if (hasLineBreaks)
                MarkCellBlock();

            if (CanStartLinkReferenceDefinition(html))
                html = html.Replace("]:", "&#93;:", StringComparison.Ordinal);

            AddContent(InlineTokenKind.RawHtml, html);
        }

        /// <summary>
        /// Adds a checkbox. The one that starts a list item is the marker of a task list item, which whitespace follows.
        /// Elsewhere, its brackets are escaped: <c>[ ](x)</c> would be a link, and <c>[x]: x</c> a link reference definition.
        /// </summary>
        private void AddInput(Element element)
        {
            if (!string.Equals(element.GetAttribute("type"), "checkbox", StringComparison.OrdinalIgnoreCase))
                return;

            var isChecked = element.HasAttribute("checked");
            if (!_context.IsSingleBlock && _context.ItemElement is not null && IsTaskListMarker(element))
            {
                // The marker is before the markers and the tags of the elements that hold the list
                GetInlineContent().InsertRange(0,
                [
                    new InlineToken(InlineTokenKind.Markdown, default, isChecked ? "[x]" : "[ ]"),
                    new InlineToken(InlineTokenKind.Space, default),
                ]);
                _inlineHasContent = true;
            }
            else
            {
                AddMarkdown(isChecked ? "\\[x\\]" : "\\[ \\]");
            }
        }

        private void AddText(Text text)
        {
            var whiteSpace = _whiteSpace.GetMode(text);
            if (whiteSpace is WhiteSpaceMode.Collapse)
            {
                AddCollapsedText(text.Data);
            }
            else
            {
                AddPreservedText(text, whiteSpace);
            }
        }

        private void AddCollapsedText(string text)
        {
            text = CollapseWhitespace(text);
            if (text is "")
                return;

            if (text is " ")
            {
                AddSpace();
                return;
            }

            if (_options.UseSimplePunctuation)
                text = ApplySimplePunctuation(text);

            GetInlineContent().Add(new InlineToken(InlineTokenKind.Text, _context.Style, text));

            // A paragraph that only holds no-break spaces is what the rich text editors write for an empty line
            _inlineHasContent = _inlineHasContent || !string.IsNullOrWhiteSpace(text);
        }

        /// <summary>
        /// Adds a text whose style preserves its line breaks, its spaces, or both. A preserved line break is a line break. A
        /// run of preserved spaces keeps one space, and the other ones are written <c>&amp;nbsp;</c>, because a renderer
        /// collapses consecutive spaces: all of them at the start of a line, where Markdown removes the indentation.
        /// </summary>
        private void AddPreservedText(Text text, WhiteSpaceMode whiteSpace)
        {
            var data = NormalizeLineEndings(text.Data);
            if (whiteSpace is WhiteSpaceMode.PreserveSpaces)
                data = data.Replace('\n', ' ');

            var lines = data.Split('\n');
            for (var i = 0; i < lines.Length; i++)
            {
                if (i > 0)
                    AddLineBreak();

                var line = lines[i];
                if (whiteSpace is WhiteSpaceMode.PreserveBreaks)
                {
                    // Collapsible spaces around a preserved line break are removed, as a browser does
                    line = CollapseWhitespace(line);
                    if (i > 0)
                        line = line.TrimStart(' ');

                    if (i < lines.Length - 1)
                        line = line.TrimEnd(' ');
                }

                // A line between two preserved line breaks has to hold something: a line made of nothing but spaces
                // would be a blank line, which ends the paragraph
                if (line.Length == 0)
                {
                    if (i > 0 && i < lines.Length - 1)
                        AddPreservedSpace();
                }
                else if (whiteSpace is WhiteSpaceMode.PreserveBreaks)
                {
                    AddCollapsedText(line);
                }
                else
                {
                    // A tab advances to a multiple of 8 columns from the start of the line, which can be in a previous text
                    var startColumn = i == 0 && line.Contains('\t', StringComparison.Ordinal) ? _whiteSpace.GetStartColumn(text) : 0;
                    AddPreservedLine(ExpandTabs(line, startColumn));
                }
            }

            void AddPreservedLine(string line)
            {
                var index = 0;
                while (index < line.Length)
                {
                    var start = index;
                    if (line[index] is not ' ')
                    {
                        var end = line.IndexOf(' ', index, StringComparison.Ordinal);
                        index = end < 0 ? line.Length : end;
                        AddCollapsedText(line[start..index]);
                        continue;
                    }

                    while (index < line.Length && line[index] is ' ')
                    {
                        if (index == start && start > 0)
                        {
                            AddSpace();
                        }
                        else
                        {
                            AddPreservedSpace();
                        }

                        index++;
                    }
                }
            }

            void AddPreservedSpace() => GetInlineContent().Add(new InlineToken(InlineTokenKind.PreservedSpace, _context.Style));

            // A tab advances to the next multiple of 8 columns, the default tab-size of CSS
            static string ExpandTabs(string line, int startColumn)
            {
                if (!line.Contains('\t', StringComparison.Ordinal))
                    return line;

                var sb = new StringBuilder(line.Length + 8);
                foreach (var c in line)
                {
                    if (c is '\t')
                    {
                        sb.Append(' ', TabSize - ((startColumn + sb.Length) % TabSize));
                    }
                    else
                    {
                        sb.Append(c);
                    }
                }

                return sb.ToString();
            }
        }

        // =====================================================================
        // Inline elements
        // =====================================================================

        private bool EnterInline(Element element)
        {
            _frames.Push(new Frame(element, FrameKind.Inline, _context));
            return true;
        }

        private bool EnterFormat(Element element, InlineFormat format)
        {
            EnterInline(element);
            _context.Style = _context.Style.Add(format);
            return true;
        }

        private bool EnterWrapper(Element element, char? marker)
        {
            if (_wrappers.Count >= MaximumWrapperDepth)
                return EnterInline(element);

            _frames.Push(new Frame(element, FrameKind.Wrapper, _context));
            var wrapper = new InlineWrapper(element.LocalName, marker, _context.Style);
            _wrappers.Add(wrapper);
            _inline?.Add(new InlineToken(InlineTokenKind.WrapperStart, wrapper.Style, Wrapper: wrapper));
            return true;
        }

        private bool EnterLink(Element element)
        {
            // GetAttribute returns null only when the attribute is absent: <a href> yields "". The text of a link cannot hold
            // another link, which the parser creates from the invalid <a><table><a>.
            if (element.GetAttribute("href") is null || _context.Link is not null)
                return EnterInline(element);

            // The text of a link cannot span blocks: a blank line, or a line that starts a block such as a list item, ends
            // the paragraph and the link is written as text. The blocks of a link are written on one line.
            var link = new Link(GetInlineContent().Count);
            _frames.Push(new Frame(element, FrameKind.Link, _context, Link: link));
            AddContent(InlineTokenKind.LinkStart, "");
            _context.IsSingleBlock = true;
            _context.Link = link;
            return true;
        }

        private void ExitLink(Frame frame)
        {
            var element = frame.Element;
            var link = frame.Link!;
            _context = frame.Context;

            var sb = new StringBuilder("](");
            AppendLinkDestinationAndTitle(sb, element.GetAttribute("href")!, element.GetAttribute("title"), isInTableCell: _context.Cell is not null);
            sb.Append(')');
            AddContent(InlineTokenKind.LinkEnd, sb.ToString());

            // A link that holds blocks is displayed on lines of its own, such as the cards of a list of articles
            if (link.HasBlocks)
            {
                if (_context.IsSingleBlock)
                {
                    SeparateBlocks();
                }
                else
                {
                    _inline!.Add(new InlineToken(InlineTokenKind.BlockSeparator, _context.Style));
                }

                // The separator before the link is only known now: the start of the link holds it
                _inline![link.StartIndex] = _inline[link.StartIndex] with { Text = _context.IsSingleBlock ? " " : "\n" };
            }
        }

        private bool EnterUnknownElement(Element element)
        {
            // Markdown would read a tag that it does not support, such as <o:p>, as text or as an autolink
            var handling = _options.UnknownElementHandling;
            if (handling is UnknownElementHandling.PassThrough && !IsRawHtmlTagName(element.TagName))
                handling = UnknownElementHandling.StripKeepContent;

            switch (handling)
            {
                case UnknownElementHandling.Strip:
                    return false;

                case UnknownElementHandling.StripKeepContent:
                    return IsUnknownBlockElement(element) ? EnterBlock(element) : EnterInline(element);

                default:
                    AddRawHtml(element);
                    return false;
            }
        }

        private enum FrameKind
        {
            Inline,
            Block,
            Heading,
            Term,
            Container,
            Table,
            Link,
            Wrapper,
        }

        /// <summary>An element whose children are being read, and the context to restore after them.</summary>
        [StructLayout(LayoutKind.Auto)]
        private readonly record struct Frame(Element Element, FrameKind Kind, Context Context, Block? Block = null, Link? Link = null);

        private sealed class Link(int startIndex)
        {
            public int StartIndex { get; } = startIndex;
            public bool HasBlocks { get; set; }
        }

        [StructLayout(LayoutKind.Auto)]
        private record struct Context
        {
            /// <summary>The blocks of the container. Not used directly in a list, whose blocks are in items.</summary>
            public List<Block> Blocks { get; set; }

            /// <summary>The list, when the content is directly in a <c>ul</c> or an <c>ol</c>.</summary>
            public ListBlock? List { get; set; }

            /// <summary>The list item that directly holds the content.</summary>
            public Element? ItemElement { get; set; }
            public ListBlock? ItemList { get; set; }

            /// <summary>The table, when the content is not in one of its cells.</summary>
            public TableBuilder? Table { get; set; }
            public List<TableRow>? RowGroup { get; set; }
            public Element? RowGroupElement { get; set; }
            public TableRow? Row { get; set; }

            /// <summary>The cell of a pipe table that holds the content, at any depth.</summary>
            public TableRowCell? Cell { get; set; }

            /// <summary>The link that holds the content, at any depth.</summary>
            public Link? Link { get; set; }

            public InlineStyle Style { get; set; }

            /// <summary>The number of containers around the content.</summary>
            public int Depth { get; set; }

            /// <summary>Whether the content is a single block, whatever its elements: a heading, a term or a link.</summary>
            public bool IsSingleBlock { get; set; }

            /// <summary>Whether a line break is written as a space.</summary>
            public bool IsSingleLine { get; set; }
            public bool IsInDefinitionList { get; set; }
            public bool CanWriteCodeBlocks { get; set; }

            public void LeaveList() => List = null;

            public void LeaveTable()
            {
                Table = null;
                RowGroup = null;
                RowGroupElement = null;
                Row = null;
            }
        }
    }

    /// <summary>The rows of a table being read, in the order of the document.</summary>
    private sealed class TableBuilder(Element element)
    {
        private readonly List<List<TableRow>> _headerGroups = [];
        private readonly List<List<TableRow>> _bodyGroups = [];
        private readonly List<List<TableRow>> _footerGroups = [];
        private List<TableRow>? _directRows;

        public Element Element { get; } = element;
        public List<Block> Caption { get; } = [];
        public int HeaderRowCount => _headerGroups.Sum(group => group.Count);

        public List<TableRow> AddGroup(string elementName)
        {
            _directRows = null;
            var group = new List<TableRow>();
            var groups = elementName switch
            {
                "thead" => _headerGroups,
                "tfoot" => _footerGroups,
                _ => _bodyGroups,
            };
            groups.Add(group);
            return group;
        }

        /// <summary>Gets the group of the consecutive rows that are directly in the table.</summary>
        public List<TableRow> GetDirectRows() => _directRows ??= AddDirectRows();

        private List<TableRow> AddDirectRows()
        {
            var group = new List<TableRow>();
            _bodyGroups.Add(group);
            return group;
        }

        /// <summary>Gets the groups in the order in which a browser displays them.</summary>
        public List<List<TableRow>> GetGroups() => [.. _headerGroups, .. _bodyGroups, .. _footerGroups];
    }
}
