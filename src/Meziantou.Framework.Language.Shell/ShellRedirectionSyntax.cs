using System.Runtime.CompilerServices;

namespace Meziantou.Framework.Language.Shell;

/// <summary>Represents an input or output redirection attached to a command.</summary>
public sealed partial class ShellRedirectionSyntax
{
    /// <summary>
    /// The here-document body this redirection introduced, for <c>&lt;&lt;</c> and <c>&lt;&lt;-</c>. The body text
    /// lives after the command line, so it is not part of this node's own text.
    /// </summary>
    public PosixHereDocumentSyntax? HereDocument
        => IsHereDocumentOperator(OperatorToken.Kind()) ? GetHereDocumentPairs(this).GetHereDocument(this) : null;

    /// <summary>The pairing of each scope that was asked for one. A node never changes, so its pairing does not either.</summary>
    private static readonly ConditionalWeakTable<SyntaxNode, HereDocumentPairs> PairsByScope = [];

    private static bool IsHereDocumentOperator(SyntaxKind kind) => kind is SyntaxKind.LessThanLessThanToken or SyntaxKind.LessThanLessThanDashToken;

    private static bool IsScope(SyntaxNode node) => node is ShellCommandSubstitutionSyntax or PosixProcessSubstitutionSyntax;

    /// <summary>
    /// Pairs the here-document redirections around <paramref name="node"/> with the bodies they introduced.
    /// </summary>
    /// <remarks>
    /// A body starts at the first line break after its redirection, so the bodies come in the same order as the
    /// redirections that introduced them, each one after its own redirection: the n-th body belongs to the n-th
    /// redirection. Where exactly a body sits depends on where that line break is -- after the statement, after a later
    /// statement on the same line, or inside a construct that started on that line -- which is why the pairing is by
    /// order rather than by position.
    /// <para>
    /// A substitution reads its own here-documents, so the pairing is done within the nearest substitution, or the
    /// whole tree. A substitution that ends on the line of the operator, as in <c>$(cat &lt;&lt;EOF)</c>, is the
    /// exception: bash reads the body after that line, in front of the ones the enclosing scope waits for.
    /// </para>
    /// <para>
    /// The pairing of a scope is worked out once: walking the tree for each here-document would make reading all of
    /// them quadratic.
    /// </para>
    /// </remarks>
    internal static HereDocumentPairs GetHereDocumentPairs(ShellSyntaxNode node)
    {
        SyntaxNode scope = node;
        while (scope.Parent is { } parent && !IsScope(scope))
        {
            scope = parent;
        }

        var pairs = GetScopePairs(scope);

        // A body announced in a substitution that ends on the same line is in an enclosing scope.
        while (node is ShellRedirectionSyntax redirection && pairs.GetHereDocument(redirection) is null && IsScope(scope) && scope.Parent is { } enclosing)
        {
            scope = enclosing;
            while (scope.Parent is { } parent && !IsScope(scope))
            {
                scope = parent;
            }

            pairs = GetScopePairs(scope);
        }

        return pairs;
    }

    private static HereDocumentPairs GetScopePairs(SyntaxNode scope) => PairsByScope.GetValue(scope, static scope => HereDocumentPairs.Create(scope));

    internal sealed class HereDocumentPairs
    {
        private readonly Dictionary<ShellRedirectionSyntax, PosixHereDocumentSyntax> _hereDocuments = [];
        private readonly Dictionary<PosixHereDocumentSyntax, ShellRedirectionSyntax> _redirections = [];

        /// <summary>The redirections of the scope whose body is not in it.</summary>
        private readonly List<ShellRedirectionSyntax> _unpaired = [];

        public PosixHereDocumentSyntax? GetHereDocument(ShellRedirectionSyntax redirection) => _hereDocuments.GetValueOrDefault(redirection);

        public ShellRedirectionSyntax? GetRedirection(PosixHereDocumentSyntax hereDocument) => _redirections.GetValueOrDefault(hereDocument);

        public static HereDocumentPairs Create(SyntaxNode scope)
        {
            var result = new HereDocumentPairs();
            var pending = new Queue<ShellRedirectionSyntax>();
            var pendingInNestedScopes = new Queue<ShellRedirectionSyntax>();
            foreach (var descendant in scope.DescendantNodes(child => ReferenceEquals(child, scope) || !IsScope(child)))
            {
                switch (descendant)
                {
                    case ShellRedirectionSyntax redirection when IsHereDocumentOperator(redirection.OperatorToken.Kind()) && redirection.Target is not null:
                        pending.Enqueue(redirection);
                        break;

                    case PosixHereDocumentSyntax hereDocument:
                        while (pendingInNestedScopes.TryDequeue(out var nested))
                        {
                            if (IsClosedBy(nested, hereDocument))
                            {
                                result.Add(nested, hereDocument);
                                break;
                            }
                        }

                        if (!result._redirections.ContainsKey(hereDocument) && pending.TryDequeue(out var owner))
                        {
                            result.Add(owner, hereDocument);
                        }

                        break;

                    case not null when !ReferenceEquals(descendant, scope) && IsScope(descendant):
                        foreach (var unpaired in GetScopePairs(descendant)._unpaired)
                        {
                            pendingInNestedScopes.Enqueue(unpaired);
                        }

                        break;
                }
            }

            result._unpaired.AddRange(pendingInNestedScopes);
            result._unpaired.AddRange(pending);

            return result;
        }

        private void Add(ShellRedirectionSyntax redirection, PosixHereDocumentSyntax hereDocument)
        {
            _hereDocuments[redirection] = hereDocument;
            _redirections[hereDocument] = redirection;
        }

        /// <summary>
        /// Returns whether <paramref name="hereDocument"/> ends with the delimiter of <paramref name="redirection"/>. Only
        /// bash reads the body of a nested redirection after the substitution, so the order alone does not pair them.
        /// </summary>
        private static bool IsClosedBy(ShellRedirectionSyntax redirection, PosixHereDocumentSyntax hereDocument)
            => !hereDocument.DelimiterToken.IsMissing
                && string.Equals(
                    hereDocument.DelimiterToken.Text.Trim('\t', '\r', '\n'),
                    Syntax.InternalSyntax.PosixParser.GetHereDocumentDelimiter(redirection.Target!.ToString(), redirection.Dialect ?? ShellDialect.Bash),
                    StringComparison.Ordinal);
    }
}
