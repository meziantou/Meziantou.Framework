using System.Runtime.CompilerServices;
using Meziantou.Framework.Language.Syntax;

namespace Meziantou.Framework.Language.Shell;

/// <summary>Builds a new tree by visiting an old one and returning replacements.</summary>
/// <remarks>
/// A node whose parts all come back unchanged is returned as it was, so rewriting a tree and changing nothing in it
/// costs nothing and keeps every node.
/// </remarks>
/// <example>
/// <code xmlns:ref="urn:meziantou:file-referencer" ref:source="../../tests/Meziantou.Framework.Language.Shell.Tests/ShellSyntaxVisitorTests.cs" ref:region="ShellSyntaxRewriter_RenameCommand" ref:dedent="true">
/// private sealed class RenameCommand : ShellSyntaxRewriter
/// {
///     public override SyntaxNode? VisitCommand(ShellCommandSyntax node)
///     {
///         if (node.Name is { } name &amp;&amp; node.NameValue == "ls")
///             return node.ReplaceNode(name, name.WithText("dir"));
///
///         return base.VisitCommand(node);
///     }
/// }
/// </code>
/// </example>
public partial class ShellSyntaxRewriter : ShellSyntaxVisitor<SyntaxNode?>
{
    /// <exception cref="InsufficientExecutionStackException">The script is nested too deeply to rewrite.</exception>
    public override SyntaxNode? Visit(ShellSyntaxNode? node)
    {
        // The rewrite recurses, and a tree can nest deeper than the stack holds: this throws an exception that can be caught
        // rather than overflowing the stack.
        RuntimeHelpers.EnsureSufficientExecutionStack();

        return base.Visit(node);
    }

    /// <summary>Rewrites a token, putting the trivia around it through <see cref="VisitTrivia"/>.</summary>
    /// <remarks>
    /// Nothing else reaches a token's trivia, so an override of <see cref="VisitTrivia"/> would never be called if
    /// this returned the token untouched. A rewrite that returns the default trivium removes it.
    /// </remarks>
    public virtual SyntaxToken VisitToken(SyntaxToken token)
    {
        var leading = VisitList(token.LeadingTrivia);
        var trailing = VisitList(token.TrailingTrivia);
        if (leading == token.LeadingTrivia && trailing == token.TrailingTrivia)
            return token;

        return token.WithLeadingTrivia(leading).WithTrailingTrivia(trailing);
    }

    public virtual SyntaxTrivia VisitTrivia(SyntaxTrivia trivia) => trivia;

    /// <summary>Rewrites each trivium of a list, dropping the ones a rewrite turned into the default trivium.</summary>
    public virtual SyntaxTriviaList VisitList(SyntaxTriviaList list)
    {
        List<SyntaxTrivia>? rewritten = null;
        for (var i = 0; i < list.Count; i++)
        {
            var visited = VisitTrivia(list[i]);
            if (rewritten is null && visited == list[i])
                continue;

            rewritten ??= [.. list.Take(i)];
            if (visited.RawKind != 0)
            {
                rewritten.Add(visited);
            }
        }

        return rewritten is null ? list : new SyntaxTriviaList(rewritten);
    }

    /// <summary>Rewrites the elements of a list. An element the rewrite returns <see langword="null"/> for is removed.</summary>
    /// <exception cref="InvalidOperationException">The rewrite returned a node that cannot take the place of the one it rewrote.</exception>
    public virtual SyntaxList<TNode> VisitList<TNode>(SyntaxList<TNode> list)
        where TNode : ShellSyntaxNode
        => SyntaxListRewriter.VisitList(list, Visit);

    /// <summary>Rewrites the elements of a separated list and its separators.</summary>
    /// <remarks>
    /// An element the rewrite returns <see langword="null"/> for is removed, together with the separator after it, or
    /// the one before it when it is the last element, and the trivia they hold.
    /// </remarks>
    /// <exception cref="InvalidOperationException">The rewrite returned a node that cannot take the place of the one it rewrote.</exception>
    public virtual SeparatedSyntaxList<TNode> VisitList<TNode>(SeparatedSyntaxList<TNode> list)
        where TNode : ShellSyntaxNode
        => SyntaxListRewriter.VisitList(list, Visit, VisitToken);

    public virtual SyntaxTokenList VisitList(SyntaxTokenList list)
    {
        List<SyntaxToken>? rewritten = null;
        for (var i = 0; i < list.Count; i++)
        {
            var visited = VisitToken(list[i]);
            if (rewritten is null && visited == list[i])
                continue;

            rewritten ??= [.. list.Take(i)];
            rewritten.Add(visited);
        }

        return rewritten is null ? list : new SyntaxTokenList(rewritten);
    }
}
