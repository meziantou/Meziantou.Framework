using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Meziantou.Framework.TaggedValues.CodeFix;

/// <summary>
/// Removes attributes without removing the documentation, the comments, and the directives around them.
/// </summary>
internal static class AttributeRemover
{
    /// <summary>
    /// Removes attributes, and the attribute lists that become empty.
    /// </summary>
    public static SyntaxNode Remove(SyntaxNode root, IReadOnlyCollection<AttributeSyntax> attributes)
    {
        if (attributes.Count is 0)
            return root;

        var removedAttributes = new HashSet<AttributeSyntax>(attributes);
        var removedListAnnotation = new SyntaxAnnotation();
        root = root.ReplaceNodes(
            removedAttributes.Select(attribute => attribute.Parent).OfType<AttributeListSyntax>().Distinct(),
            (list, _) => list.Attributes.All(removedAttributes.Contains) ? list.WithAdditionalAnnotations(removedListAnnotation) : RemoveFromList(list, removedAttributes));

        return RemoveLists(root, [.. root.GetAnnotatedNodes(removedListAnnotation).Cast<AttributeListSyntax>().OrderBy(list => list.SpanStart)]);
    }

    /// <summary>
    /// Adds a space before the tokens that follow the removed trivia, when the removal joins them with the previous token, e.g. <c>return/* comment */x</c>.
    /// </summary>
    /// <param name="root">The root of the document.</param>
    /// <param name="leadingAnnotation">The annotation of the tokens whose leading trivia changed.</param>
    /// <param name="trailingAnnotation">The annotation of the tokens whose trailing trivia changed.</param>
    public static SyntaxNode SeparateTokens(SyntaxNode root, SyntaxAnnotation leadingAnnotation, SyntaxAnnotation trailingAnnotation)
    {
        var tokens = root.GetAnnotatedTokens(leadingAnnotation)
            .Concat(root.GetAnnotatedTokens(trailingAnnotation).Select(token => token.GetNextToken()))
            .Where(token => AreJoined(token.GetPreviousToken(), token))
            .Distinct()
            .ToList();

        return root.ReplaceTokens(tokens, (token, _) => token.WithLeadingTrivia(SyntaxFactory.Space));
    }

    private static bool AreJoined(SyntaxToken previousToken, SyntaxToken token)
    {
        if (previousToken.HasTrailingTrivia || token.HasLeadingTrivia || previousToken.Text.Length is 0 || token.Text.Length is 0)
            return false;

        return SyntaxFactory.ParseToken(previousToken.Text + token.Text).Text != previousToken.Text;
    }

    /// <summary>
    /// Removes some of the attributes of a list, each one with one separator.
    /// </summary>
    private static AttributeListSyntax RemoveFromList(AttributeListSyntax list, HashSet<AttributeSyntax> removedAttributes)
    {
        var attributes = new List<AttributeSyntax>();
        var separators = new List<SyntaxToken>();

        // [First, Second,]: an attribute goes with the separator that follows it. Without the last separator, it goes with the one before it,
        // except the attributes before the first one that remains.
        var hasTrailingSeparator = list.Attributes.SeparatorCount == list.Attributes.Count;
        var isPreviousRemoved = false;

        // The trivia of the removed tokens, up to the next token that remains
        var removedTrivia = new List<SyntaxTrivia>();
        SyntaxTriviaList? firstLeadingTrivia = null;
        for (var i = 0; i < list.Attributes.Count; i++)
        {
            var attribute = list.Attributes[i];
            if (removedAttributes.Contains(attribute))
            {
                isPreviousRemoved = true;
                if (attributes.Count > 0 && !hasTrailingSeparator)
                {
                    AddTokenTrivia(list.Attributes.GetSeparator(i - 1));
                }

                firstLeadingTrivia ??= attribute.GetLeadingTrivia();
                removedTrivia.AddRange(attribute.GetLeadingTrivia());
                removedTrivia.AddRange(attribute.GetTrailingTrivia());
                if (attributes.Count is 0 || hasTrailingSeparator)
                {
                    AddTokenTrivia(list.Attributes.GetSeparator(i));
                }

                continue;
            }

            if (attributes.Count is 0)
            {
                // The attribute takes the place of the first one
                if (firstLeadingTrivia is { } leadingTrivia)
                {
                    removedTrivia.AddRange(attribute.GetLeadingTrivia());
                    var isStartOfLine = list.OpenBracketToken.TrailingTrivia.Any(SyntaxKind.EndOfLineTrivia);
                    attribute = attribute.WithLeadingTrivia(removedTrivia.Exists(IsContent) ? RemoveEmptyLines(removedTrivia).SkipWhile(trivia => !isStartOfLine && trivia.IsKind(SyntaxKind.WhitespaceTrivia)) : leadingTrivia);
                    removedTrivia.Clear();
                }
            }
            else if (!hasTrailingSeparator)
            {
                separators.Add(MoveRemovedTrivia(list.Attributes.GetSeparator(i - 1)));
            }
            else if (isPreviousRemoved)
            {
                attribute = attribute.WithLeadingTrivia(MoveTriviaAfterSeparator(attribute.GetLeadingTrivia()));
            }

            attributes.Add(attribute);
            isPreviousRemoved = false;
            if (hasTrailingSeparator)
            {
                separators.Add(list.Attributes.GetSeparator(i));
            }
        }

        var closeBracketToken = list.CloseBracketToken;
        if (!hasTrailingSeparator)
        {
            closeBracketToken = MoveRemovedTrivia(closeBracketToken);
        }
        else if (isPreviousRemoved)
        {
            var newTrivia = MoveTriviaAfterSeparator(closeBracketToken.LeadingTrivia);
            closeBracketToken = closeBracketToken.WithLeadingTrivia(IsStartOfLine(newTrivia, list.OpenBracketToken, previousTrivia: []) ? newTrivia : TrimEnd(newTrivia));
        }

        return list.WithAttributes(SyntaxFactory.SeparatedList(attributes, separators)).WithCloseBracketToken(closeBracketToken);

        void AddTokenTrivia(SyntaxToken token)
        {
            removedTrivia.AddRange(token.LeadingTrivia);
            removedTrivia.AddRange(token.TrailingTrivia);
        }

        SyntaxToken MoveRemovedTrivia(SyntaxToken token)
        {
            if (removedTrivia.Exists(IsContent))
            {
                removedTrivia.AddRange(token.LeadingTrivia);
                var newTrivia = RemoveEmptyLines(removedTrivia);
                token = token.WithLeadingTrivia(IsStartOfLine(newTrivia, previousToken: default, previousTrivia: []) ? newTrivia : TrimEnd(newTrivia));
            }

            removedTrivia.Clear();
            return token;
        }

        // Moves the trivia after the last separator that remains, and the trivia of the removed tokens, before the next token
        List<SyntaxTrivia> MoveTriviaAfterSeparator(SyntaxTriviaList nextTrivia)
        {
            var separator = separators[^1];
            separators[^1] = separator.WithTrailingTrivia();
            var newTrivia = RemoveEmptyLines([.. separator.TrailingTrivia, .. removedTrivia, .. nextTrivia]);
            removedTrivia.Clear();
            return newTrivia;
        }
    }

    /// <summary>
    /// Removes attribute lists, in the order of the document, and moves the trivia around them to the next token.
    /// </summary>
    private static SyntaxNode RemoveLists(SyntaxNode root, List<AttributeListSyntax> lists)
    {
        if (lists.Count is 0)
            return root;

        var leadingTrivia = new Dictionary<SyntaxToken, List<SyntaxTrivia>>();
        var trailingTrivia = new Dictionary<SyntaxToken, List<SyntaxTrivia>>();
        var previousToken = default(SyntaxToken);
        foreach (var list in lists)
        {
            // When the previous list is removed too, the trivia around it is already in the leading trivia of this list
            var firstToken = list.GetFirstToken(includeZeroWidth: true);
            if (leadingTrivia.TryGetValue(firstToken, out var trivia))
            {
                leadingTrivia.Remove(firstToken);
            }
            else
            {
                trivia = [.. firstToken.LeadingTrivia];
                previousToken = firstToken.GetPreviousToken();
            }

            var previousTrivia = trailingTrivia.TryGetValue(previousToken, out var changedTrivia) ? changedTrivia : [.. previousToken.TrailingTrivia];
            var listTrailingTrivia = list.GetTrailingTrivia();
            var isEndOfLine = listTrailingTrivia.Any(SyntaxKind.EndOfLineTrivia);
            if (isEndOfLine && !listTrailingTrivia.Any(IsContent))
            {
                if (IsStartOfLine(trivia, previousToken, previousTrivia))
                {
                    // The list is alone on its line: remove the line
                    TrimEnd(trivia);
                }
                else
                {
                    // The list ends the line: remove the spaces before it, and keep the line break
                    if (trivia.Count > 0)
                    {
                        TrimEnd(trivia);
                    }
                    else
                    {
                        trailingTrivia[previousToken] = TrimEnd(previousTrivia);
                    }

                    trivia.Add(listTrailingTrivia.Last(item => item.IsKind(SyntaxKind.EndOfLineTrivia)));
                }
            }
            else
            {
                trivia.AddRange(listTrailingTrivia.SkipWhile(item => item.IsKind(SyntaxKind.WhitespaceTrivia)));
            }

            var nextToken = list.GetLastToken(includeZeroWidth: true).GetNextToken(includeZeroWidth: true);
            trivia.AddRange(nextToken.LeadingTrivia);
            leadingTrivia[nextToken] = trivia;
        }

        var listAnnotation = new SyntaxAnnotation();
        var leadingAnnotation = new SyntaxAnnotation();
        var trailingAnnotation = new SyntaxAnnotation();
        root = root.ReplaceSyntax(
            lists,
            (_, list) => list.WithoutTrivia().WithAdditionalAnnotations(listAnnotation),
            leadingTrivia.Keys.Union(trailingTrivia.Keys),
            (token, newToken) =>
            {
                if (leadingTrivia.TryGetValue(token, out var newLeadingTrivia))
                {
                    newToken = newToken.WithLeadingTrivia(newLeadingTrivia).WithAdditionalAnnotations(leadingAnnotation);
                }

                return trailingTrivia.TryGetValue(token, out var newTrailingTrivia) ? newToken.WithTrailingTrivia(newTrailingTrivia) : newToken;
            },
            [],
            (_, trivia) => trivia);

        // The directives inside a list can start or end a section that contains other code
        root = root.RemoveNodes(root.GetAnnotatedNodes(listAnnotation), SyntaxRemoveOptions.KeepUnbalancedDirectives)!;
        return SeparateTokens(root, leadingAnnotation, trailingAnnotation);
    }

    private static bool IsStartOfLine(List<SyntaxTrivia> leadingTrivia, SyntaxToken previousToken, List<SyntaxTrivia> previousTrivia)
    {
        for (var i = leadingTrivia.Count - 1; i >= 0; i--)
        {
            if (!leadingTrivia[i].IsKind(SyntaxKind.WhitespaceTrivia))
                return EndsLine(leadingTrivia[i]);
        }

        return previousToken.IsKind(SyntaxKind.None) || (previousTrivia.Count > 0 && EndsLine(previousTrivia[^1]));
    }

    private static bool EndsLine(SyntaxTrivia trivia)
    {
        return trivia.IsKind(SyntaxKind.EndOfLineTrivia) || trivia.IsKind(SyntaxKind.SingleLineDocumentationCommentTrivia) || trivia.IsDirective;
    }

    private static bool IsContent(SyntaxTrivia trivia)
    {
        return !trivia.IsKind(SyntaxKind.WhitespaceTrivia) && !trivia.IsKind(SyntaxKind.EndOfLineTrivia);
    }

    /// <summary>
    /// Removes the lines without content, such as the line of a removed attribute, and the spaces at the end of the lines.
    /// </summary>
    private static List<SyntaxTrivia> RemoveEmptyLines(List<SyntaxTrivia> trivia)
    {
        var result = new List<SyntaxTrivia>();
        foreach (var item in trivia)
        {
            if (item.IsKind(SyntaxKind.EndOfLineTrivia))
            {
                TrimEnd(result);
                if (result.Count > 0 && EndsLine(result[^1]))
                    continue;
            }
            else if (item.IsKind(SyntaxKind.WhitespaceTrivia) && result.Count > 0 && result[^1].IsKind(SyntaxKind.WhitespaceTrivia))
            {
                // The spaces before and after a removed token
                continue;
            }

            result.Add(item);
        }

        return result;
    }

    private static List<SyntaxTrivia> TrimEnd(List<SyntaxTrivia> trivia)
    {
        while (trivia.Count > 0 && trivia[^1].IsKind(SyntaxKind.WhitespaceTrivia))
        {
            trivia.RemoveAt(trivia.Count - 1);
        }

        return trivia;
    }

}
