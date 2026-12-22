namespace Meziantou.Framework.Language.Syntax;

/// <summary>Rewrites the lists of a tree for the rewriter of each language, so that all of them follow the same rules.</summary>
/// <remarks>
/// A rewrite that returns <see langword="null"/> removes the element, and one that returns a node that cannot be in the list
/// throws, rather than losing the element without saying so.
/// </remarks>
internal static class SyntaxListRewriter
{
    /// <summary>Rewrites the elements of a list that has no separators.</summary>
    /// <exception cref="InvalidOperationException">The rewrite returned a node that cannot take the place of the one it rewrote.</exception>
    public static SyntaxList<TNode> VisitList<TNode>(SyntaxList<TNode> list, Func<TNode, SyntaxNode?> visit)
        where TNode : SyntaxNode
    {
        List<TNode>? rewritten = null;
        for (var i = 0; i < list.Count; i++)
        {
            var node = list[i];
            var visited = VisitElement(node, visit);
            if (rewritten is null && ReferenceEquals(visited, node))
                continue;

            rewritten ??= [.. list.Take(i)];
            if (visited is not null)
            {
                rewritten.Add(visited);
            }
        }

        return rewritten is null ? list : new SyntaxList<TNode>(rewritten);
    }

    /// <summary>Rewrites the elements of a separated list and its separators.</summary>
    /// <remarks>
    /// An element that is removed goes with the separator after it, or the one before it when it is the last element, and the
    /// trivia they hold.
    /// </remarks>
    /// <exception cref="InvalidOperationException">The rewrite returned a node that cannot take the place of the one it rewrote.</exception>
    public static SeparatedSyntaxList<TNode> VisitList<TNode>(SeparatedSyntaxList<TNode> list, Func<TNode, SyntaxNode?> visit, Func<SyntaxToken, SyntaxToken> visitToken)
        where TNode : SyntaxNode
    {
        var withSeparators = list.GetWithSeparators();
        List<SyntaxNodeOrToken>? rewritten = null;
        for (var i = 0; i < withSeparators.Count; i++)
        {
            var item = withSeparators[i];
            SyntaxNodeOrToken visited;
            if (item.AsNode(out var node))
            {
                if (VisitElement((TNode)node, visit) is not { } visitedNode)
                {
                    rewritten ??= [.. withSeparators.Take(i)];
                    if (i + 1 < withSeparators.Count)
                    {
                        // The separator after the element goes with it
                        i++;
                    }
                    else if (rewritten.Count > 0)
                    {
                        // The last element has no separator after it, so the one before it goes
                        rewritten.RemoveAt(rewritten.Count - 1);
                    }

                    continue;
                }

                visited = visitedNode;
            }
            else
            {
                visited = visitToken(item.AsToken());
            }

            if (rewritten is null && visited == item)
                continue;

            rewritten ??= [.. withSeparators.Take(i)];
            rewritten.Add(visited);
        }

        return rewritten is null ? list : new SeparatedSyntaxList<TNode>(new SyntaxNodeOrTokenList(rewritten));
    }

    private static TNode? VisitElement<TNode>(TNode node, Func<TNode, SyntaxNode?> visit)
        where TNode : SyntaxNode
        => visit(node) switch
        {
            null => null,
            TNode result => result,
            var other => throw new InvalidOperationException($"A {node.Green.KindText} cannot be replaced with a {other.Green.KindText}: it has to be a {typeof(TNode).Name}."),
        };
}
