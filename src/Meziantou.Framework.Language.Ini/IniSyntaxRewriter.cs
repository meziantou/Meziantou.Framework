using System.Runtime.CompilerServices;
using Meziantou.Framework.Language.Syntax;

namespace Meziantou.Framework.Language.Ini;

/// <summary>Builds a new tree by visiting an old one and returning replacements.</summary>
public class IniSyntaxRewriter : IniSyntaxVisitor<SyntaxNode?>
{
    /// <exception cref="InsufficientExecutionStackException">The document is nested too deeply to rewrite.</exception>
    public override SyntaxNode? Visit(IniSyntaxNode? node)
    {
        // The rewrite recurses, and a tree can nest deeper than the stack holds: this throws an exception that can be caught
        // rather than overflowing the stack.
        RuntimeHelpers.EnsureSufficientExecutionStack();

        return base.Visit(node);
    }

    public override SyntaxNode? VisitIniDocument(IniDocumentSyntax node)
    {
        ArgumentNullException.ThrowIfNull(node);

        return node.Update(VisitList(node.Entries), VisitToken(node.EndOfFileToken));
    }

    public override SyntaxNode? VisitIniSection(IniSectionSyntax node)
    {
        ArgumentNullException.ThrowIfNull(node);

        return node.Update(VisitToken(node.OpenBracketToken), VisitToken(node.NameToken), VisitToken(node.CloseBracketToken));
    }

    public override SyntaxNode? VisitIniProperty(IniPropertySyntax node)
    {
        ArgumentNullException.ThrowIfNull(node);

        return node.Update(VisitToken(node.KeyToken), VisitToken(node.SeparatorToken), VisitToken(node.ValueToken), VisitList(node.ContinuationTokens));
    }

    public override SyntaxNode? VisitIniSkippedText(IniSkippedTextSyntax node)
    {
        ArgumentNullException.ThrowIfNull(node);

        return node.Update(VisitList(node.Tokens));
    }

    /// <summary>Rewrites a token, putting the trivia around it through <see cref="VisitTrivia"/>.</summary>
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
        where TNode : IniSyntaxNode
        => SyntaxListRewriter.VisitList(list, Visit);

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
