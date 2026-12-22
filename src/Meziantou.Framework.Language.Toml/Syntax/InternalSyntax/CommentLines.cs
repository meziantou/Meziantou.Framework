using Meziantou.Framework.Language.InternalSyntax;
using Meziantou.Framework.Language.Syntax;
using GreenToken = Meziantou.Framework.Language.InternalSyntax.SyntaxToken;

namespace Meziantou.Framework.Language.Toml.Syntax.InternalSyntax;

/// <summary>Ends the lines of the comments that would hide what an edit puts after them.</summary>
internal static class CommentLines
{
    /// <summary>Ends the line of each comment between the brackets of an array or an inline table that something follows on its line.</summary>
    /// <remarks>
    /// The parser reads a comment up to its line break, so what it built meets this already, and an edit changes no line
    /// other than its own. The line break added is the first one between the items, or a line feed.
    /// </remarks>
    public static void EndInList(ref GreenNode openToken, ref GreenNode? list, ref GreenNode closeToken)
    {
        var items = new GreenNode?[GreenNodeList.Count(list) + 2];
        items[0] = openToken;
        GreenNodeList.ToArray(list).CopyTo(items, 1);
        items[^1] = closeToken;

        GreenNode? endOfLine = null;
        var changed = false;
        var isFollowed = false;
        for (var i = items.Length - 1; i >= 0; i--)
        {
            if (items[i] is not { } item)
                continue;

            if (i > 0 && GetOpenCommentIndex((item.GetFirstTerminal() as GreenToken)?.LeadingTrivia) >= 0)
            {
                item = EndLeadingComment(item, endOfLine ??= FindEndOfLine(items));
            }

            if (isFollowed && GetOpenCommentIndex((item.GetLastTerminal() as GreenToken)?.TrailingTrivia) >= 0)
            {
                item = SyntaxNodeRemover.AppendTrailingTrivia(item, endOfLine ??= FindEndOfLine(items));
            }

            isFollowed |= item.FullWidth > 0;
            changed |= !ReferenceEquals(item, items[i]);
            items[i] = item;
        }

        if (!changed)
            return;

        openToken = items[0]!;
        list = SyntaxFactory.ListNode(items.AsSpan(1..^1));
        closeToken = items[^1]!;
    }

    /// <summary>Returns <paramref name="node"/> with a line break after the comment in front of it that has none.</summary>
    public static GreenNode EndLeadingComment(GreenNode node, GreenNode endOfLine)
        => SyntaxNodeRemover.ReplaceEdgeToken(node, first: true, token => token.WithTrivia(GreenNodeList.Insert(token.LeadingTrivia, GetOpenCommentIndex(token.LeadingTrivia) + 1, [endOfLine]), token.TrailingTrivia));

    /// <summary>Gets the index of the last comment in <paramref name="trivia"/> when no line break follows it, or -1.</summary>
    public static int GetOpenCommentIndex(GreenNode? trivia)
    {
        var index = -1;
        var count = GreenNodeList.Count(trivia);
        for (var i = 0; i < count; i++)
        {
            switch ((SyntaxKind?)GreenNodeList.ElementAt(trivia, i)?.RawKind)
            {
                case SyntaxKind.CommentTrivia:
                    index = i;
                    break;
                case SyntaxKind.EndOfLineTrivia:
                    index = -1;
                    break;
            }
        }

        return index;
    }

    /// <summary>Gets the first line break around <paramref name="items"/>, or a line feed when there is none.</summary>
    public static GreenNode FindEndOfLine(ReadOnlySpan<GreenNode?> items)
    {
        foreach (var item in items)
        {
            if (FindEndOfLine((item?.GetFirstTerminal() as GreenToken)?.LeadingTrivia) is { } leading)
                return leading;

            if (FindEndOfLine((item?.GetLastTerminal() as GreenToken)?.TrailingTrivia) is { } trailing)
                return trailing;
        }

        return SyntaxFactory.Trivia(SyntaxKind.EndOfLineTrivia, "\n");
    }

    /// <summary>Gets the first line break in <paramref name="trivia"/>, leaving out a carriage return on its own, which TOML does not allow.</summary>
    private static GreenNode? FindEndOfLine(GreenNode? trivia)
    {
        var count = GreenNodeList.Count(trivia);
        for (var i = 0; i < count; i++)
        {
            if (GreenNodeList.ElementAt(trivia, i) is { RawKind: (int)SyntaxKind.EndOfLineTrivia, ContainsDiagnostics: false } item)
                return item;
        }

        return null;
    }
}
