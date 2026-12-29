namespace Meziantou.Framework.Language.InternalSyntax;

/// <summary>Adds elements to a separated list, with the separators that go between them.</summary>
internal static class SeparatorHelper
{
    /// <summary>Adds <paramref name="nodes"/> after the last element.</summary>
    /// <param name="items">The elements and the separators of the list.</param>
    /// <param name="nodes">The elements to add.</param>
    /// <param name="createSeparator">Gives the separator to put after an element.</param>
    public static void Append(List<GreenNode?> items, ReadOnlySpan<GreenNode?> nodes, Func<GreenNode?, GreenNode> createSeparator)
    {
        // A separator already at the end becomes an interior one, so another is added only when there is none
        if (items.Count > 0 && items.Count % 2 == 0)
        {
            FillMissingSeparator(items, items.Count - 1, nodes[0], createSeparator);
        }

        foreach (var node in nodes)
        {
            if (items.Count % 2 == 1)
            {
                items.Add(createSeparator(items[^1]));
            }

            items.Add(node);
        }
    }

    /// <summary>Adds <paramref name="nodes"/> in front of the element at <paramref name="index"/>.</summary>
    /// <param name="items">The elements and the separators of the list.</param>
    /// <param name="index">The place of the element among the elements and the separators.</param>
    /// <param name="nodes">The elements to add.</param>
    /// <param name="createSeparator">Gives the separator to put after an element.</param>
    public static void InsertBefore(List<GreenNode?> items, int index, ReadOnlySpan<GreenNode?> nodes, Func<GreenNode?, GreenNode> createSeparator)
    {
        if (index > 0)
        {
            // A line break is what keeps the element apart from the one before it, and goes on doing so for the last new node
            if (items[index - 1] is SyntaxToken { IsMissing: true, FullWidth: 0 } && StartsWithLineBreak(items[index]))
            {
                InsertAfter(items, index - 2, nodes, createSeparator);
                return;
            }

            FillMissingSeparator(items, index - 1, nodes[0], createSeparator);
        }

        var added = new GreenNode?[nodes.Length << 1];
        for (var i = 0; i < nodes.Length; i++)
        {
            added[i << 1] = nodes[i];
            added[(i << 1) + 1] = createSeparator(nodes[i]);
        }

        items.InsertRange(index, added);
    }

    /// <summary>Adds <paramref name="nodes"/> after the element at <paramref name="index"/>.</summary>
    /// <param name="items">The elements and the separators of the list.</param>
    /// <param name="index">The place of the element among the elements and the separators.</param>
    /// <param name="nodes">The elements to add.</param>
    /// <param name="createSeparator">Gives the separator to put after an element.</param>
    public static void InsertAfter(List<GreenNode?> items, int index, ReadOnlySpan<GreenNode?> nodes, Func<GreenNode?, GreenNode> createSeparator)
    {
        if (index + 1 >= items.Count)
        {
            Append(items, nodes, createSeparator);
            return;
        }

        // The separator after an element, and the comment after that separator, are about the element: they stay with it
        if (items[index + 1] is not { IsMissing: true })
        {
            InsertBefore(items, index + 2, nodes, createSeparator);
            return;
        }

        var added = new GreenNode?[nodes.Length << 1];
        for (var i = 0; i < nodes.Length; i++)
        {
            added[i << 1] = createSeparator(i == 0 ? items[index] : nodes[i - 1]);
            added[(i << 1) + 1] = nodes[i];
        }

        items.InsertRange(index + 1, added);
        var missing = index + 1 + added.Length;
        if (missing + 1 < items.Count)
        {
            FillMissingSeparator(items, missing, items[missing + 1], createSeparator);
        }
    }

    /// <summary>
    /// Puts a separator where the text has none and an element that was not there before is now, unless a line break keeps the
    /// elements apart. A separator that is there gets a line break when only that ends the element before it.
    /// </summary>
    private static void FillMissingSeparator(List<GreenNode?> items, int index, GreenNode? following, Func<GreenNode?, GreenNode> createSeparator)
    {
        var previous = items[index - 1];
        if (items[index] is SyntaxToken { IsMissing: false } separator)
        {
            // The language writes a line break rather than a separator after an element that would take what follows
            if (!HasLineBreak(separator.TrailingTrivia) && !StartsWithLineBreak(following) && createSeparator(previous) is SyntaxToken { IsMissing: true, FullWidth: > 0 } lineBreak)
            {
                items[index] = separator.WithTrivia(separator.LeadingTrivia, SyntaxList.Concat(separator.TrailingTrivia, SyntaxList.Concat(lineBreak.LeadingTrivia, lineBreak.TrailingTrivia)));
            }

            return;
        }

        if (items[index] is not SyntaxToken { IsMissing: true, FullWidth: 0 })
            return;

        // A comment or a line continuation in front of the line break would touch the element before it, which may take it as a part of its text
        if (HasLineBreak((previous?.GetLastTerminal() as SyntaxToken)?.TrailingTrivia) || (StartsWithLineBreak(following) && !StartsWithComment(following)))
            return;

        items[index] = createSeparator(previous);
    }

    /// <summary>Whether there is a line break in front of the text of <paramref name="node"/>, or at its start as in a here-document.</summary>
    private static bool StartsWithLineBreak(GreenNode? node)
        => node?.GetFirstTerminal() is SyntaxToken token && (HasLineBreak(token.LeadingTrivia) || token.Text is ['\r' or '\n', ..]);

    /// <summary>
    /// Whether what is in front of the text of <paramref name="node"/> starts with a character that is trivia only because of what
    /// precedes it, and a part of a word right after one: the <c>#</c> of a comment, a percent sign that cmd ignores, or a
    /// line continuation.
    /// </summary>
    private static bool StartsWithComment(GreenNode? node)
    {
        if (node?.GetFirstTerminal() is not SyntaxToken { LeadingTrivia: { FullWidth: > 0 } trivia })
            return false;

        // cmd ignores a percent sign after the blanks, the delimiters, and the lone carriage returns in front of a command, and
        // not after its name
        var text = trivia.ToFullString();

        return text is ['#' or '`' or '\\', ..] || text.AsSpan().TrimStart(" \t\v\f,;=\r") is ['%', ..];
    }

    private static bool HasLineBreak(GreenNode? trivia) => trivia is not null && trivia.ToFullString().AsSpan().ContainsAny('\r', '\n');

    /// <summary>Returns a copy of the first separator that can be reused, or <see langword="null"/> when there is none.</summary>
    /// <param name="items">The elements and the separators of the list.</param>
    /// <param name="canReuse">Whether a separator can go between any two elements. All of them can when omitted.</param>
    public static GreenNode? FindReusable(IReadOnlyList<GreenNode?> items, Func<GreenNode, bool>? canReuse = null)
    {
        foreach (var item in items)
        {
            // A missing separator writes nothing, so the elements around a copy of it would become one
            if (item is SyntaxToken { IsMissing: false } separator && (canReuse is null || canReuse(separator)))
                return WithoutComments(separator);
        }

        return null;
    }

    /// <summary>Returns <paramref name="separator"/> with its spaces and its line breaks, and nothing else of what is around it.</summary>
    private static GreenNode WithoutComments(SyntaxToken separator)
    {
        var leading = KeepLayout(separator.LeadingTrivia);
        var trailing = KeepLayout(separator.TrailingTrivia);
        GreenNode result = separator;
        if (!ReferenceEquals(leading, separator.LeadingTrivia) || !ReferenceEquals(trailing, separator.TrailingTrivia))
        {
            result = separator.WithTrivia(leading, trailing);
        }

        // What is said of a separator is not true of its copies
        if (result.GetDiagnostics().Length > 0)
        {
            result = result.SetDiagnostics(diagnostics: null);
        }

        return result.GetAnnotations().Length > 0 ? result.SetAnnotations(annotations: null) : result;
    }

    private static GreenNode? KeepLayout(GreenNode? trivia)
    {
        var items = GreenNodeList.ToArray(trivia);
        if (Array.TrueForAll(items, IsLayout))
            return trivia;

        var kept = new List<GreenNode?>(items.Length);
        foreach (var item in items)
        {
            if (IsLayout(item))
            {
                kept.Add(item);
            }
            else if (kept.Count > 0 && !EndsLine(kept[^1]))
            {
                // The spaces in front of a comment are there for the comment
                kept.RemoveAt(kept.Count - 1);
            }
        }

        return SyntaxList.List([.. kept]);
    }

    private static bool IsLayout(GreenNode? trivia) => trivia is { ContainsSkippedText: false, ContainsDiagnostics: false, ContainsAnnotations: false } && string.IsNullOrWhiteSpace(trivia.TerminalText);

    private static bool EndsLine(GreenNode? trivia) => trivia?.TerminalText is [.., '\r' or '\n'];
}
