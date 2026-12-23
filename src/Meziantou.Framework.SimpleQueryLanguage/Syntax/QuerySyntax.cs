using System.CodeDom.Compiler;

namespace Meziantou.Framework.SimpleQueryLanguage.Syntax;

/// <summary>Represents a query syntax node in the abstract syntax tree.</summary>
public abstract partial class QuerySyntax : QueryNodeOrToken
{
    /// <summary>Parses a query string into a syntax tree.</summary>
    /// <param name="text">The query string to parse.</param>
    /// <returns>The root node of the parsed syntax tree.</returns>
    /// <exception cref="QueryTooComplexException">The query nests expressions too deeply to be parsed.</exception>
    public static QuerySyntax Parse(string text)
    {
        return Parse(text, out _);
    }

    /// <summary>Parses a query string into a syntax tree, and reports the problems found in it.</summary>
    /// <param name="text">The query string to parse.</param>
    /// <param name="diagnostics">
    /// When this method returns, the problems found in the query, such as unbalanced parentheses or operators without
    /// operand, in the order they appear in it. The list is empty when the query has no problem.
    /// </param>
    /// <returns>The root node of the parsed syntax tree. It is the same tree as <see cref="Parse(string)"/> returns.</returns>
    /// <exception cref="QueryTooComplexException">The query nests expressions too deeply to be parsed.</exception>
    /// <remarks>
    /// Keys are not checked: only a builder knows which keys have a handler. Use <see cref="Query{T}.Diagnostics"/> or
    /// <see cref="ExpressionQuery{T}.Diagnostics"/> to get the unknown keys too.
    /// </remarks>
    public static QuerySyntax Parse(string text, out IReadOnlyList<QueryDiagnostic> diagnostics)
    {
        ArgumentNullException.ThrowIfNull(text);

        var parser = new Parser(Lexer.Tokenize(text));
        try
        {
            var result = parser.Parse();
            diagnostics = parser.Diagnostics;
            return result;
        }
        catch (InsufficientExecutionStackException ex)
        {
            throw new QueryTooComplexException("The query nests expressions too deeply to be parsed", ex);
        }
    }

    /// <summary>
    /// Adds a diagnostic for each key-value query of the tree whose key <paramref name="isKnownKey"/> rejects, and
    /// returns all the diagnostics in the order they appear in the query.
    /// </summary>
    internal static IReadOnlyList<QueryDiagnostic> AddUnknownKeyDiagnostics(QuerySyntax root, IReadOnlyList<QueryDiagnostic> diagnostics, Func<string, bool> isKnownKey)
    {
        List<QueryDiagnostic>? unknownKeys = null;

        // Walk with a loop down the left operands: a long conjunction is a left-leaning tree as deep as its term count. Right
        // operands are usually terms, which are checked right away; the others wait on a stack, created only for them.
        Stack<QuerySyntax>? stack = null;
        QuerySyntax? node = root;
        while (node is not null)
        {
            switch (node)
            {
                case AndQuerySyntax andQuery:
                    VisitOperand(andQuery.Right, ref stack, ref unknownKeys, isKnownKey);
                    node = andQuery.Left;
                    continue;

                case OrQuerySyntax orQuery:
                    VisitOperand(orQuery.Right, ref stack, ref unknownKeys, isKnownKey);
                    node = orQuery.Left;
                    continue;

                case NegatedQuerySyntax negatedQuery:
                    node = negatedQuery.Query;
                    continue;

                case ParenthesizedQuerySyntax parenthesizedQuery:
                    node = parenthesizedQuery.Query;
                    continue;

                default:
                    VisitOperand(node, ref stack, ref unknownKeys, isKnownKey);
                    break;
            }

            node = stack is not null && stack.TryPop(out var next) ? next : null;
        }

        if (unknownKeys is null)
            return diagnostics;

        return [.. diagnostics.Concat(unknownKeys).OrderBy(diagnostic => diagnostic.Span.Start)];

        static void VisitOperand(QuerySyntax node, ref Stack<QuerySyntax>? stack, ref List<QueryDiagnostic>? unknownKeys, Func<string, bool> isKnownKey)
        {
            switch (node)
            {
                case KeyValueQuerySyntax keyValue:
                    // The key is a text token, so its value is its text and reading it does not allocate a substring
                    if (!isKnownKey(keyValue.KeyToken.Value ?? keyValue.KeyToken.Text))
                    {
                        unknownKeys ??= [];
                        unknownKeys.Add(QueryDiagnostic.UnknownKey(keyValue.KeyToken));
                    }

                    break;

                case TextQuerySyntax:
                    break;

                default:
                    stack ??= new Stack<QuerySyntax>();
                    stack.Push(node);
                    break;
            }
        }
    }

    /// <summary>The deepest indentation <see cref="ToString"/> writes, so that the size of the text stays proportional to the one of the query.</summary>
    private const int MaxIndent = 32;

    /// <summary>
    /// Returns a multi-line text describing the tree, for debugging. A chain of the same operator, such as <c>a b c</c>, is
    /// written as one operator followed by all its operands.
    /// </summary>
    public override string ToString()
    {
        using var stringWriter = new StringWriter();
        using (var writer = new IndentedTextWriter(stringWriter))
        {
            // Walk with an explicit stack: a long conjunction is a left-leaning tree as deep as its term count,
            // so recursing would overflow the stack. An entry holds either a node to write or a closing parenthesis.
            var stack = new Stack<(QuerySyntax? Node, int Indent)>();
            stack.Push((this, 0));

            while (stack.TryPop(out var item))
            {
                writer.Indent = Math.Min(item.Indent, MaxIndent);
                switch (item.Node)
                {
                    case null:
                        writer.WriteLine(")");
                        break;

                    case TextQuerySyntax node:
                        writer.WriteLine(node.TextToken);
                        break;

                    case KeyValueQuerySyntax node:
                        writer.Write(node.KeyToken);
                        writer.Write(" ");
                        writer.Write(node.OperatorToken);
                        writer.Write(" ");
                        writer.Write(node.ValueToken);
                        writer.WriteLine();
                        break;

                    case OrQuerySyntax node:
                    {
                        writer.WriteLine("OR");
                        QuerySyntax operand = node;
                        while (operand is OrQuerySyntax orQuery)
                        {
                            stack.Push((orQuery.Right, item.Indent + 1));
                            operand = orQuery.Left;
                        }

                        stack.Push((operand, item.Indent + 1));
                        break;
                    }

                    case AndQuerySyntax node:
                    {
                        writer.WriteLine("AND");
                        QuerySyntax operand = node;
                        while (operand is AndQuerySyntax andQuery)
                        {
                            stack.Push((andQuery.Right, item.Indent + 1));
                            operand = andQuery.Left;
                        }

                        stack.Push((operand, item.Indent + 1));
                        break;
                    }

                    case NegatedQuerySyntax node:
                        writer.WriteLine("NOT");
                        stack.Push((node.Query, item.Indent + 1));
                        break;

                    case ParenthesizedQuerySyntax node:
                        writer.WriteLine("(");
                        stack.Push((null, item.Indent));
                        stack.Push((node.Query, item.Indent + 1));
                        break;
                }
            }
        }

        return stringWriter.ToString();
    }
}
