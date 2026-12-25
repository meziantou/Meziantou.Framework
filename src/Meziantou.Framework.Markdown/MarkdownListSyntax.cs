using System.Collections.Immutable;
using Meziantou.Framework.Language.InternalSyntax;
using SyntaxToken = Meziantou.Framework.Language.SyntaxToken;

namespace Meziantou.Framework.Markdown;

/// <summary>A list: list items with the same kind of marker.</summary>
public sealed class MarkdownListSyntax : MarkdownBlockSyntax
{
    internal MarkdownListSyntax(GreenNode green, SyntaxNode? parent, int position)
        : base(green, parent, position)
    {
    }

    private ImmutableArray<MarkdownListItemSyntax> _items;

    // 0 when not computed yet, 1 when the list is tight, 2 when it is loose
    private int _tight;

    /// <summary>Gets the items of the list.</summary>
    public ImmutableArray<MarkdownListItemSyntax> Items => GetNodes(ref _items);

    /// <summary>Gets a value indicating whether the items are numbered.</summary>
    public bool IsOrdered => FirstMarker is { Length: > 0 } marker && marker[0] is not ('-' or '+' or '*');

    /// <summary>Gets how the items of an ordered list are numbered, or <see langword="null"/> for a bullet list.</summary>
    public MarkdownOrderedListStyle? OrderedStyle => IsOrdered ? (MarkdownOrderedListStyle)(Items[0].MarkerToken.Value is int style ? style : 0) : null;

    /// <summary>Gets the number of the first item of an ordered list, or <see langword="null"/> for a bullet list.</summary>
    /// <remarks>The letters and the roman numbers are numbers too: <c>c.</c> is 3, and <c>iv.</c> is 4.</remarks>
    public int? StartNumber
    {
        get
        {
            var marker = FirstMarker.AsSpan(0, Math.Max(FirstMarker.Length - 1, 0));
            return OrderedStyle switch
            {
                null => null,
                MarkdownOrderedListStyle.LowerAlpha or MarkdownOrderedListStyle.UpperAlpha => (marker[0] | 0x20) - 'a' + 1,
                MarkdownOrderedListStyle.LowerRoman or MarkdownOrderedListStyle.UpperRoman => Parsing.BlockParser.RomanToNumber(marker),
                _ => int.Parse(marker, System.Globalization.CultureInfo.InvariantCulture),
            };
        }
    }

    /// <summary>Gets the character of the markers: <c>-</c>, <c>+</c> or <c>*</c> for a bullet list, <c>.</c> or <c>)</c> for an ordered list.</summary>
    public char MarkerCharacter => FirstMarker is { Length: > 0 } marker ? marker[^1] : '\0';

    /// <summary>
    /// Gets a value indicating whether the list is tight: no blank line separates two of its items, or two blocks of one
    /// of its items. The paragraphs of a tight list are rendered without <c>&lt;p&gt;</c>.
    /// </summary>
    /// <remarks>
    /// As on GitHub, a table of <see cref="MarkdownExtensions.Tables"/> that has only a header counts as followed by a blank line,
    /// also when it ends a nested list.
    /// </remarks>
    public bool IsTight
    {
        get
        {
            if (_tight == 0)
            {
                _tight = ComputeIsTight() ? 1 : 2;
            }

            return _tight == 1;
        }
    }

    private string FirstMarker => Items.Length == 0 ? "" : Items[0].MarkerToken.Text;

    private bool ComputeIsTight()
    {
        var items = Items;
        var quoteDepth = 0;
        for (var ancestor = Parent; ancestor is not null; ancestor = ancestor.Parent)
        {
            if (ancestor is MarkdownBlockQuoteSyntax or MarkdownAlertSyntax)
            {
                quoteDepth++;
            }
        }
        if (HasBlankLineBetween(items, quoteDepth))
        {
            return false;
        }

        for (var i = 0; i < items.Length; i++)
        {
            var item = items[i];
            if (HasBlankLineBetween(item.Blocks, quoteDepth) || HasBlankLineInCustomContainers(item.Blocks, quoteDepth, lastIsExempt: i == items.Length - 1) || HasBlankLineInDefinitionLists(item.Blocks, quoteDepth, lastIsExempt: i == items.Length - 1))
            {
                return false;
            }

            // Nothing follows the last block of the last item
            var blocks = item.Blocks;
            var count = i == items.Length - 1 ? blocks.Length - 1 : blocks.Length;
            for (var j = 0; j < count; j++)
            {
                if (EndsWithHeaderOnlyTable(blocks[j]))
                {
                    return false;
                }
            }
        }

        return true;
    }

    // GitHub reads the delimiter row that ends a table as a blank line. As a blank line, it counts for the lists that the block ends
    // too, but not through the other containers, such as a block quote.
    private static bool EndsWithHeaderOnlyTable(MarkdownBlockSyntax block)
    {
        while (block is MarkdownListSyntax list)
        {
            if (list.Items is not [.., { Blocks: [.., var lastBlock] }])
            {
                return false;
            }

            block = lastBlock;
        }

        return block is MarkdownTableSyntax { HasOnlyHeader: true };
    }

    // As in Markdig, a blank line in a custom container of an item, between its fences and its blocks, makes the list loose. Markdig
    // counts it after the container, at the level of the item, and ignores the blank lines at the end of the last item: the
    // blank lines of the last block of the last item do not count.
    private static bool HasBlankLineInCustomContainers(ImmutableArray<MarkdownBlockSyntax> blocks, int quoteDepth, bool lastIsExempt)
    {
        for (var index = 0; index < blocks.Length; index++)
        {
            if (blocks[index] is not MarkdownCustomContainerSyntax container)
            {
                continue;
            }

            var exempt = lastIsExempt && index == blocks.Length - 1;
            var children = container.Blocks;
            var openingLineEnd = container.OpeningFenceToken;
            foreach (var child in container.ChildNodesAndTokens())
            {
                if (child.AsNode() is MarkdownBlockSyntax)
                {
                    break;
                }

                openingLineEnd = child.IsToken ? child.AsToken() : child.AsNode()!.GetLastToken();
            }

            var closing = container.ClosingFenceToken;
            if (exempt)
            {
                continue;
            }

            if (children.Length == 0
                ? closing.RawKind != 0 && IsBlankLineBetween(openingLineEnd, closing, quoteDepth)
                : IsBlankLineBetween(openingLineEnd, children[0].GetFirstToken(), quoteDepth) || HasBlankLineBetween(children, quoteDepth) || (closing.RawKind != 0 && IsBlankLineBetween(children[^1].GetLastToken(), closing, quoteDepth)) || HasBlankLineInCustomContainers(children, quoteDepth, lastIsExempt: false) || HasBlankLineInDefinitionLists(children, quoteDepth, lastIsExempt: false))
            {
                return true;
            }
        }

        return false;
    }

    // As in Markdig, a blank line in a definition list of an item makes the list loose, as the ones of a custom container. The
    // definition closes its blocks at a blank line, so the blank lines are between the children of the definition. A blank line in
    // the last block of a nested list counts for the list around it.
    private static bool HasBlankLineInDefinitionLists(ImmutableArray<MarkdownBlockSyntax> blocks, int quoteDepth, bool lastIsExempt)
    {
        var count = lastIsExempt ? blocks.Length - 1 : blocks.Length;
        for (var index = 0; index < count; index++)
        {
            var block = blocks[index];
            while (block is MarkdownListSyntax { Items: [.., { Blocks: [.., var lastBlock] }] })
            {
                block = lastBlock;
            }

            if (block is MarkdownDefinitionListSyntax list && HasBlankLineInDefinitionList(list, quoteDepth))
            {
                return true;
            }
        }

        return false;
    }

    private static bool HasBlankLineInDefinitionList(MarkdownDefinitionListSyntax list, int quoteDepth)
    {
        var items = list.Items;
        for (var index = 0; index < items.Length; index++)
        {
            // Markdig removes the blank line before the terms that add a definition to the list
            if (index > 0 && items[index].Terms.Length == 0 && IsBlankLineBetween(items[index - 1].GetLastToken(), items[index].GetFirstToken(), quoteDepth))
            {
                return true;
            }

            if (HasBlankLineBetweenChildren(items[index], quoteDepth))
            {
                return true;
            }
        }

        return false;
    }

    private static bool HasBlankLineBetweenChildren(MarkdownSyntaxNode node, int quoteDepth)
    {
        SyntaxToken previous = default;
        foreach (var child in node.ChildNodesAndTokens())
        {
            var first = child.IsToken ? child.AsToken() : child.AsNode()!.GetFirstToken();
            if (previous.RawKind != 0 && IsBlankLineBetween(previous, first, quoteDepth))
            {
                return true;
            }

            previous = child.IsToken ? child.AsToken() : child.AsNode()!.GetLastToken();
        }

        return false;
    }

    private static bool HasBlankLineBetween<T>(ImmutableArray<T> nodes, int quoteDepth)
        where T : MarkdownSyntaxNode
    {
        for (var i = 1; i < nodes.Length; i++)
        {
            if (IsBlankLineBetween(nodes[i - 1].GetLastToken(), nodes[i].GetFirstToken(), quoteDepth))
            {
                return true;
            }
        }

        return false;
    }

    // A line between the tokens that has nothing but the markers of the containers of the list is blank. The marker of a block
    // quote in the list is not: the line is a line of the quote. The text between the tokens is trivia: the end of the line of the
    // first one, unless it ends the line, such as a line of code, and the lines before the second.
    private static bool IsBlankLineBetween(SyntaxToken last, SyntaxToken first, int quoteDepth)
    {
        // The lines of the gap are read in the text of the trivia, without creating it: each line that a line ending ends is
        // checked, from the second one unless the first token ends its line. The line endings are the ones of CommonMark, a \r\n
        // being one even when the trivia of the two tokens split it.
        var state = new GapState(firstLineToCheck: last.Text is [.., '\n' or '\r'] ? 0 : 1, quoteDepth);
        foreach (var trivia in last.TrailingTrivia)
        {
            if (state.HasBlankLine(trivia.ToString()))
            {
                return true;
            }
        }

        foreach (var trivia in first.LeadingTrivia)
        {
            if (state.HasBlankLine(trivia.ToString()))
            {
                return true;
            }
        }

        return false;
    }

    private struct GapState(int firstLineToCheck, int quoteDepth)
    {
        private int _line;
        private int _quoteMarkers;
        private bool _afterCarriageReturn;

        public bool HasBlankLine(string text)
        {
            foreach (var c in text)
            {
                var afterCarriageReturn = _afterCarriageReturn;
                _afterCarriageReturn = c == '\r';
                if (c is '\r' or '\n')
                {
                    // The \n of a \r\n ends the line that the \r ended
                    if (c == '\n' && afterCarriageReturn)
                    {
                        continue;
                    }

                    if (_line >= firstLineToCheck && _quoteMarkers <= quoteDepth)
                    {
                        return true;
                    }

                    _line++;
                    _quoteMarkers = 0;
                }
                else if (c == '>')
                {
                    _quoteMarkers++;
                }
            }

            return false;
        }
    }

    public override void Accept(MarkdownSyntaxVisitor visitor)
    {
        ArgumentNullException.ThrowIfNull(visitor);

        visitor.VisitMarkdownList(this);
    }

    public override TResult? Accept<TResult>(MarkdownSyntaxVisitor<TResult> visitor)
        where TResult : default
    {
        ArgumentNullException.ThrowIfNull(visitor);

        return visitor.VisitMarkdownList(this);
    }
}
