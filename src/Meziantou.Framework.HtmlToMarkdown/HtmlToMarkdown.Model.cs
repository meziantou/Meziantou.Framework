using System.Runtime.InteropServices;
using Meziantou.Framework.WebPlatform.Dom;

namespace Meziantou.Framework;

public static partial class HtmlToMarkdown
{
    // =========================================================================
    // Blocks
    // =========================================================================

    // DocumentBuilder reads the DOM into these blocks, and BlockWriter writes them. The containers (Quote, List and
    // Definition) nest up to DocumentBuilder.MaximumContainerDepth levels.
    private abstract class Block;

    private sealed class Paragraph(List<InlineToken> content) : Block
    {
        public List<InlineToken> Content { get; } = content;
    }

    private sealed class Heading(int level, List<InlineToken> content) : Block
    {
        public int Level { get; } = level;
        public List<InlineToken> Content { get; } = content;
    }

    private sealed class ThematicBreak : Block;

    private sealed class CodeBlock(string content, string? language) : Block
    {
        public string Content { get; } = content;
        public string? Language { get; } = language;
    }

    private sealed class RawHtmlBlock(string html) : Block
    {
        public string Html { get; } = html;
    }

    private sealed class Quote : Block
    {
        public List<Block> Children { get; } = [];
    }

    private sealed class ListBlock(bool isOrdered) : Block
    {
        public bool IsOrdered { get; } = isOrdered;
        public bool IsLoose { get; set; }
        public List<ListItem> Items { get; } = [];

        /// <summary>Adds an item that is numbered after the previous one, unless <paramref name="number"/> is set.</summary>
        public ListItem AddItem(int? number = null)
        {
            var item = new ListItem(number ?? NextNumber);
            Items.Add(item);
            NextNumber = Math.Min(item.Number + 1, MaximumListStart);
            return item;
        }

        public int NextNumber { get; set; } = 1;
    }

    private sealed class ListItem(int number)
    {
        public int Number { get; } = number;
        public List<Block> Children { get; } = [];
    }

    private sealed class Term(List<InlineToken> content) : Block
    {
        public List<InlineToken> Content { get; } = content;
    }

    private sealed class Definition : Block
    {
        public List<Block> Children { get; } = [];
    }

    /// <param name="rowGroups">The rows of each <c>thead</c>, <c>tbody</c> and <c>tfoot</c>: a cell cannot span the rows of another group.</param>
    private sealed class Table(List<List<TableRow>> rowGroups) : Block
    {
        public List<List<TableRow>> RowGroups { get; } = rowGroups;
    }

    private sealed class TableRow(Element element)
    {
        public Element Element { get; } = element;
        public List<TableRowCell> Cells { get; } = [];
    }

    private sealed class TableRowCell(Element element)
    {
        public Element Element { get; } = element;
        public List<Block> Children { get; } = [];

        /// <summary>Gets or sets a value indicating whether the cell holds blocks that a pipe table cannot write.</summary>
        public bool HasBlocks { get; set; }
    }

    // =========================================================================
    // Inline content
    // =========================================================================

    private enum InlineTokenKind
    {
        /// <summary>A text, not escaped. Its ASCII whitespace is collapsed.</summary>
        Text,

        /// <summary>A collapsible space.</summary>
        Space,

        /// <summary>A space that a style preserves.</summary>
        PreservedSpace,

        LineBreak,

        /// <summary>A line break between two blocks written in the same paragraph. It adds nothing to a line break.</summary>
        BlockSeparator,

        /// <summary>Markdown written as it is, such as a code span.</summary>
        Markdown,

        /// <summary>An element of the document written as raw HTML.</summary>
        RawHtml,

        LinkStart,

        /// <summary>The end of a link. The text of the token is the Markdown that closes the link.</summary>
        LinkEnd,

        /// <summary>The start of an element that is written between two tags or two markers (see <see cref="InlineWrapper"/>).</summary>
        WrapperStart,
        WrapperEnd,
    }

    [StructLayout(LayoutKind.Auto)]
    private readonly record struct InlineToken(InlineTokenKind Kind, InlineStyle Style, string Text = "", InlineWrapper? Wrapper = null);

    /// <summary>
    /// A <c>sub</c>, <c>sup</c>, <c>u</c> or <c>kbd</c> element written between its tags, without its attributes, or between
    /// two <paramref name="Marker"/> characters.
    /// </summary>
    private sealed record InlineWrapper(string TagName, char? Marker, InlineStyle Style);

    // The elements that are written between two markers, and that mean the same when they are nested or split
    private enum InlineFormat
    {
        None,
        Strong,
        Emphasis,
        Strikethrough,
        Underline,
    }

    /// <summary>The set of formats of an inline content, from the outermost to the innermost.</summary>
    [StructLayout(LayoutKind.Auto)]
    private readonly record struct InlineStyle
    {
        // Each format takes 4 bits. The outermost is in the lowest ones.
        private readonly ushort _value;

        private InlineStyle(ushort value) => _value = value;

        public int Count => _value switch
        {
            0 => 0,
            < 1 << 4 => 1,
            < 1 << 8 => 2,
            < 1 << 12 => 3,
            _ => 4,
        };

        public InlineFormat this[int index] => (InlineFormat)((_value >> (index * 4)) & 0xF);

        public bool Contains(InlineFormat format)
        {
            for (var value = _value; value != 0; value >>= 4)
            {
                if ((InlineFormat)(value & 0xF) == format)
                    return true;
            }

            return false;
        }

        public InlineStyle Add(InlineFormat format)
            => Contains(format) ? this : new((ushort)(_value | ((int)format << (Count * 4))));
    }
}
