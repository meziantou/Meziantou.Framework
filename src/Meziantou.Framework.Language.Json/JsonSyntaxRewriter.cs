using System.Runtime.CompilerServices;
using Meziantou.Framework.Language.Syntax;

namespace Meziantou.Framework.Language.Json;

/// <summary>Builds a new tree by visiting an old one and returning replacements.</summary>
/// <remarks>
/// <para>
/// A node whose parts all come back unchanged is returned as it was, so rewriting a tree and changing nothing in it
/// costs nothing and keeps every node.
/// </para>
/// <para>
/// Return <see langword="null"/> for an element of a list, such as a member or an element of an array, to remove it. A node
/// that has to be there, such as the value of a member, is kept.
/// </para>
/// </remarks>
/// <example>
/// <code xmlns:ref="urn:meziantou:file-referencer" ref:source="../../tests/Meziantou.Framework.Language.Json.Tests/JsonSyntaxTreeTests.cs" ref:region="JsonSyntaxRewriter_RenameMembers" ref:dedent="true">
/// private sealed class RenameMembers : JsonSyntaxRewriter
/// {
///     public override SyntaxNode? VisitJsonMember(JsonMemberSyntax node)
///     {
///         // Rewrite the value first, so the members of nested objects are renamed too
///         var member = (JsonMemberSyntax)base.VisitJsonMember(node)!;
///
///         return member.WithName(member.Name.ToUpperInvariant());
///     }
/// }
/// </code>
/// </example>
public class JsonSyntaxRewriter : JsonSyntaxVisitor<SyntaxNode?>
{
    /// <exception cref="InsufficientExecutionStackException">The document is nested too deeply to rewrite.</exception>
    public override SyntaxNode? Visit(JsonSyntaxNode? node)
    {
        // The rewrite recurses, and a tree built by hand can nest deeper than the stack holds
        RuntimeHelpers.EnsureSufficientExecutionStack();

        return base.Visit(node);
    }

    public override SyntaxNode? VisitJsonDocument(JsonDocumentSyntax node)
    {
        ArgumentNullException.ThrowIfNull(node);

        return node.Update(VisitList(node.Values), VisitToken(node.EndOfFileToken));
    }

    public override SyntaxNode? VisitJsonObject(JsonObjectSyntax node)
    {
        ArgumentNullException.ThrowIfNull(node);

        return node.Update(VisitToken(node.OpenBraceToken), VisitList(node.Members), VisitToken(node.CloseBraceToken));
    }

    public override SyntaxNode? VisitJsonMember(JsonMemberSyntax node)
    {
        ArgumentNullException.ThrowIfNull(node);

        return node.Update(VisitToken(node.NameToken), VisitToken(node.ColonToken), (JsonValueSyntax?)Visit(node.Value) ?? node.Value);
    }

    public override SyntaxNode? VisitJsonArray(JsonArraySyntax node)
    {
        ArgumentNullException.ThrowIfNull(node);

        return node.Update(VisitToken(node.OpenBracketToken), VisitList(node.Elements), VisitToken(node.CloseBracketToken));
    }

    public override SyntaxNode? VisitJsonString(JsonStringSyntax node)
    {
        ArgumentNullException.ThrowIfNull(node);

        return node.Update(VisitToken(node.StringToken));
    }

    public override SyntaxNode? VisitJsonNumber(JsonNumberSyntax node)
    {
        ArgumentNullException.ThrowIfNull(node);

        return node.Update(VisitToken(node.NumberToken));
    }

    public override SyntaxNode? VisitJsonLiteral(JsonLiteralSyntax node)
    {
        ArgumentNullException.ThrowIfNull(node);

        return node.Update(VisitToken(node.LiteralToken));
    }

    public override SyntaxNode? VisitJsonSkippedText(JsonSkippedTextSyntax node)
    {
        ArgumentNullException.ThrowIfNull(node);

        return node.Update(VisitList(node.Tokens));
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
        where TNode : JsonSyntaxNode
        => SyntaxListRewriter.VisitList(list, Visit);

    /// <summary>Rewrites the elements of a separated list and its separators.</summary>
    /// <remarks>
    /// An element the rewrite returns <see langword="null"/> for is removed, together with the separator after it, or
    /// the one before it when it is the last element, and the trivia they hold.
    /// </remarks>
    /// <exception cref="InvalidOperationException">The rewrite returned a node that cannot take the place of the one it rewrote.</exception>
    public virtual SeparatedSyntaxList<TNode> VisitList<TNode>(SeparatedSyntaxList<TNode> list)
        where TNode : JsonSyntaxNode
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
