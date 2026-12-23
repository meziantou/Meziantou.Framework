using System.CodeDom.Compiler;
using System.Diagnostics;
using System.Runtime.CompilerServices;
using Meziantou.Framework.SimpleQueryLanguage.Syntax;

namespace Meziantou.Framework.SimpleQueryLanguage.Binding;

/// <summary>Represents a bound query node in the query tree after semantic analysis.</summary>
public abstract class BoundQuery
{
    /// <summary>
    /// The largest number of disjunctions a query may expand to. Converting to disjunctive normal form
    /// distributes AND over OR, so the term count grows exponentially with the number of OR groups.
    /// </summary>
    private const int MaxDisjunctions = 8192;

    /// <summary>
    /// The largest number of terms, summed over all disjunctions, a query may expand to. Distributing copies
    /// the terms combined with an OR group into every disjunction, so a few OR groups next to a long list of
    /// terms stay under <see cref="MaxDisjunctions"/> while still producing millions of terms.
    /// </summary>
    private const int MaxTerms = 1 << 18;

    /// <summary>
    /// The largest number of AND and OR groups nested in each other. Evaluating, compiling and translating a query recurse
    /// through its groups, on threads whose stack can be small, and an overflow of the stack kills the process.
    /// </summary>
    private const int MaxGroupDepth = 100;

    /// <summary>
    /// Creates the tree the builders evaluate: a term, or a <see cref="BoundGroupQuery"/> whose operands alternate between AND
    /// and OR. Negations are moved onto the terms, and nested groups of the same kind are merged, so the size of the tree is the
    /// one of the query, and its depth does not depend on the length of the chains.
    /// </summary>
    /// <exception cref="QueryTooComplexException">The query nests expressions too deeply, or has too many terms.</exception>
    internal static BoundQuery CreateTree(QuerySyntax syntax)
    {
        try
        {
            var termCount = 0;
            return CreateTree(syntax, isNegated: false, depth: 0, ref termCount);
        }
        catch (InsufficientExecutionStackException ex)
        {
            throw new QueryTooComplexException("The query nests expressions too deeply to be evaluated", ex);
        }
    }

    private static BoundQuery CreateTree(QuerySyntax node, bool isNegated, int depth, ref int termCount)
    {
        node = SkipParenthesesAndNegations(node, ref isNegated);
        if (!TryGetChainOperands(node, isNegated, out _, out _, out var isAnd))
        {
            termCount++;
            EnsureTermCountIsSupported(termCount);
            return CreateTerm(node, isNegated);
        }

        if (depth >= MaxGroupDepth)
            throw new QueryTooComplexException($"The query nests more than {MaxGroupDepth} AND and OR groups");

        var operandCount = CountOperands(node, isNegated, isAnd);
        EnsureTermCountIsSupported(operandCount);

        var previousTermCount = termCount;
        var operands = new BoundQuery[operandCount];
        var index = operands.Length;
        FillOperands(node, isNegated, isAnd, operands, ref index, depth, ref termCount);
        Debug.Assert(index is 0);
        return new BoundGroupQuery(isAnd, operands, termCount - previousTermCount);

        static void EnsureTermCountIsSupported(int count)
        {
            if (count > MaxTerms)
                throw new QueryTooComplexException($"The query has more than {MaxTerms} terms");
        }

        // Chains are walked with a loop down their left operands, as the parser builds them as left-leaning trees as deep as
        // their term count. Only the right operands that continue the chain, as in a (b (c d)), recurse.
        static int CountOperands(QuerySyntax node, bool isNegated, bool isAnd)
        {
            RuntimeHelpers.EnsureSufficientExecutionStack();

            var count = 0;
            while (true)
            {
                node = SkipParenthesesAndNegations(node, ref isNegated);
                if (!TryGetChainOperands(node, isNegated, out var left, out var right, out var nodeIsAnd) || nodeIsAnd != isAnd)
                    return count + 1;

                count += CountOperands(right, isNegated, isAnd);
                node = left;
            }
        }

        // The right operands are filled first, from the end of the array
        static void FillOperands(QuerySyntax node, bool isNegated, bool isAnd, BoundQuery[] operands, ref int index, int depth, ref int termCount)
        {
            RuntimeHelpers.EnsureSufficientExecutionStack();

            while (true)
            {
                node = SkipParenthesesAndNegations(node, ref isNegated);
                if (!TryGetChainOperands(node, isNegated, out var left, out var right, out var nodeIsAnd) || nodeIsAnd != isAnd)
                {
                    operands[--index] = CreateTree(node, isNegated, depth + 1, ref termCount);
                    return;
                }

                FillOperands(right, isNegated, isAnd, operands, ref index, depth, ref termCount);
                node = left;
            }
        }
    }

    /// <summary>Creates a disjunctive normal form representation of the query syntax tree.</summary>
    /// <remarks>
    /// The size of the result can grow exponentially with the number of OR groups combined with AND. The builders do not use
    /// it: they evaluate the groups of the query as they are.
    /// </remarks>
    /// <param name="syntax">The query syntax tree to bind.</param>
    /// <returns>A list of disjunctions, where each disjunction is a list of conjunctions.</returns>
    /// <exception cref="QueryTooComplexException">The query nests expressions too deeply, or expands to too many disjunctions or terms.</exception>
    public static IReadOnlyList<IReadOnlyList<BoundQuery>> Create(QuerySyntax syntax)
    {
        ArgumentNullException.ThrowIfNull(syntax);

        try
        {
            if (TryCreateDisjunctiveNormalFormWithoutDistribution(syntax) is { } disjunctiveNormalForm)
                return disjunctiveNormalForm;

            var result = CreateInternal(syntax);
            EnsureDisjunctiveNormalFormSizeIsSupported(result);

            return ToDisjunctiveNormalForm(result, isNegated: false);
        }
        catch (InsufficientExecutionStackException ex)
        {
            throw new QueryTooComplexException("The query nests expressions too deeply to be evaluated", ex);
        }
    }

    /// <summary>
    /// Computes the size of the disjunctive normal form without materializing it, so an oversized query
    /// is rejected before any work is done.
    /// </summary>
    private static void EnsureDisjunctiveNormalFormSizeIsSupported(BoundQuery node)
    {
        var (disjunctions, terms) = MeasureDisjunctiveNormalForm(node, isNegated: false);
        EnsureDisjunctiveNormalFormSizeIsSupported(disjunctions, terms);
    }

    private static void EnsureDisjunctiveNormalFormSizeIsSupported(long disjunctions, long terms)
    {
        if (disjunctions > MaxDisjunctions)
            throw new QueryTooComplexException($"The query expands to more than {MaxDisjunctions} disjunctions. Reduce the number of OR groups combined with AND.");

        if (terms > MaxTerms)
            throw new QueryTooComplexException($"The query expands to more than {MaxTerms} terms. Reduce the number of terms combined with OR groups.");
    }

    /// <summary>
    /// Creates the disjunctive normal form of a query that is already an OR of ANDs of terms, once negations are moved onto
    /// the terms, such as <c>a b OR -(c OR d)</c>. Most queries have this shape. They need no distribution, so the terms are
    /// read from the syntax tree into arrays of the right size, instead of binding the tree and walking it twice. The result
    /// is the one of <see cref="ToDisjunctiveNormalForm"/>, in the same order. Returns <see langword="null"/> for any other query.
    /// </summary>
    /// <remarks>
    /// Chains are walked with a loop down their left operands, as the parser builds them as left-leaning trees as deep as
    /// their term count, and the right operands are filled first, from the end of the arrays.
    /// </remarks>
    private static BoundQuery[][]? TryCreateDisjunctiveNormalFormWithoutDistribution(QuerySyntax syntax)
    {
        var (disjunctionCount, termCount) = MeasureDisjunctions(syntax, isNegated: false);
        if (disjunctionCount < 0)
            return null;

        EnsureDisjunctiveNormalFormSizeIsSupported(disjunctionCount, termCount);

        var disjunctions = new BoundQuery[disjunctionCount][];
        var index = disjunctions.Length;
        FillDisjunctions(syntax, isNegated: false, disjunctions, ref index);
        Debug.Assert(index is 0);
        return disjunctions;

        // Returns -1 disjunctions when a conjunction holds an OR, as it needs a distribution
        static (int Disjunctions, long Terms) MeasureDisjunctions(QuerySyntax node, bool isNegated)
        {
            RuntimeHelpers.EnsureSufficientExecutionStack();

            var (disjunctions, terms) = (0, 0L);
            while (true)
            {
                node = SkipParenthesesAndNegations(node, ref isNegated);
                if (!TryGetChainOperands(node, isNegated, out var left, out var right, out var isAnd) || isAnd)
                {
                    var conjunctionTerms = CountConjunctionTerms(node, isNegated);
                    return conjunctionTerms < 0 ? (-1, -1) : (disjunctions + 1, terms + conjunctionTerms);
                }

                var (rightDisjunctions, rightTerms) = MeasureDisjunctions(right, isNegated);
                if (rightDisjunctions < 0)
                    return (-1, -1);

                (disjunctions, terms) = (disjunctions + rightDisjunctions, terms + rightTerms);
                node = left;
            }
        }

        // Returns -1 when the conjunction holds an OR
        static int CountConjunctionTerms(QuerySyntax node, bool isNegated)
        {
            RuntimeHelpers.EnsureSufficientExecutionStack();

            var count = 0;
            while (true)
            {
                node = SkipParenthesesAndNegations(node, ref isNegated);
                if (!TryGetChainOperands(node, isNegated, out var left, out var right, out var isAnd))
                    return count + 1;

                if (!isAnd)
                    return -1;

                var rightCount = CountConjunctionTerms(right, isNegated);
                if (rightCount < 0)
                    return -1;

                count += rightCount;
                node = left;
            }
        }

        static void FillDisjunctions(QuerySyntax node, bool isNegated, BoundQuery[][] disjunctions, ref int index)
        {
            while (true)
            {
                node = SkipParenthesesAndNegations(node, ref isNegated);
                if (!TryGetChainOperands(node, isNegated, out var left, out var right, out var isAnd) || isAnd)
                {
                    var terms = new BoundQuery[CountConjunctionTerms(node, isNegated)];
                    var termIndex = terms.Length;
                    FillConjunction(node, isNegated, terms, ref termIndex);
                    Debug.Assert(termIndex is 0);
                    disjunctions[--index] = terms;
                    return;
                }

                FillDisjunctions(right, isNegated, disjunctions, ref index);
                node = left;
            }
        }

        static void FillConjunction(QuerySyntax node, bool isNegated, BoundQuery[] terms, ref int index)
        {
            while (true)
            {
                node = SkipParenthesesAndNegations(node, ref isNegated);
                if (!TryGetChainOperands(node, isNegated, out var left, out var right, out _))
                {
                    terms[--index] = CreateTerm(node, isNegated);
                    return;
                }

                FillConjunction(right, isNegated, terms, ref index);
                node = left;
            }
        }
    }

    private static BoundQuery CreateTerm(QuerySyntax node, bool isNegated)
    {
        return node switch
        {
            TextQuerySyntax textQuery => CreateTextExpression(textQuery, isNegated),
            KeyValueQuerySyntax keyValueQuery => CreateKeyValueExpression(keyValueQuery, isNegated),
            _ => throw new ArgumentOutOfRangeException(nameof(node), $"Unexpected node {node.Kind}"),
        };
    }

    private static QuerySyntax SkipParenthesesAndNegations(QuerySyntax node, ref bool isNegated)
    {
        while (true)
        {
            switch (node)
            {
                case ParenthesizedQuerySyntax parenthesizedQuery:
                    node = parenthesizedQuery.Query;
                    break;

                case NegatedQuerySyntax negatedQuery:
                    node = negatedQuery.Query;
                    isNegated = !isNegated;
                    break;

                default:
                    return node;
            }
        }
    }

    /// <summary>Gets the operands of an AND or OR node, taking into account that negation swaps AND and OR.</summary>
    private static bool TryGetChainOperands(QuerySyntax node, bool isNegated, [NotNullWhen(true)] out QuerySyntax? left, [NotNullWhen(true)] out QuerySyntax? right, out bool isAnd)
    {
        switch (node)
        {
            case AndQuerySyntax andQuery:
                (left, right, isAnd) = (andQuery.Left, andQuery.Right, !isNegated);
                return true;

            case OrQuerySyntax orQuery:
                (left, right, isAnd) = (orQuery.Left, orQuery.Right, isNegated);
                return true;

            default:
                (left, right, isAnd) = (null, null, false);
                return false;
        }
    }

    private static (int Disjunctions, int Terms) MeasureDisjunctiveNormalForm(BoundQuery node, bool isNegated)
    {
        RuntimeHelpers.EnsureSufficientExecutionStack();

        while (node is BoundNegatedQuery negatedQuery)
        {
            node = negatedQuery.Query;
            isNegated = !isNegated;
        }

        if (!TryGetOperands(node, isNegated, out _, out _, out var isAnd))
            return (1, 1);

        // Measure the operands of the whole chain in a loop, as a long chain is a tree as deep as its term count
        var (disjunctions, terms) = (0, 0);
        foreach (var (operand, operandIsNegated) in GetChainOperands(node, isNegated, isAnd))
        {
            var (operandDisjunctions, operandTerms) = MeasureDisjunctiveNormalForm(operand, operandIsNegated);
            if (disjunctions is 0)
            {
                (disjunctions, terms) = (operandDisjunctions, operandTerms);
            }
            else if (isAnd)
            {
                // Saturating arithmetic: the exact sizes can overflow an int, and anything past the limit is equally rejected.
                // AND pairs every disjunction with every disjunction of the operand, so each side's terms are repeated once per disjunction of the other side.
                (disjunctions, terms) = (
                    Saturate((long)disjunctions * operandDisjunctions, MaxDisjunctions),
                    Saturate(((long)terms * operandDisjunctions) + ((long)operandTerms * disjunctions), MaxTerms));
            }
            else
            {
                (disjunctions, terms) = (
                    Saturate((long)disjunctions + operandDisjunctions, MaxDisjunctions),
                    Saturate((long)terms + operandTerms, MaxTerms));
            }
        }

        return (disjunctions, terms);

        static int Saturate(long value, int max) => (int)Math.Min(value, max + 1L);
    }

    private static BoundQuery CreateInternal(QuerySyntax syntax)
    {
        RuntimeHelpers.EnsureSufficientExecutionStack();

        return syntax.Kind switch
        {
            QuerySyntaxKind.TextQuery => CreateTextExpression((TextQuerySyntax)syntax),
            QuerySyntaxKind.KeyValueQuery => CreateKeyValueExpression((KeyValueQuerySyntax)syntax),
            QuerySyntaxKind.OrQuery or QuerySyntaxKind.AndQuery => CreateChainExpression(syntax),
            QuerySyntaxKind.NegatedQuery => CreateNegatedExpression((NegatedQuerySyntax)syntax),
            QuerySyntaxKind.ParenthesizedQuery => CreateParenthesizedExpression((ParenthesizedQuerySyntax)syntax),
            _ => throw new ArgumentOutOfRangeException(nameof(syntax), $"Unexpected node {syntax.Kind}"),
        };
    }

    private static BoundTextQuery CreateTextExpression(TextQuerySyntax node, bool isNegated = false)
    {
        Debug.Assert(node.TextToken.Value is not null);

        return new BoundTextQuery(isNegated, node.TextToken.Value);
    }

    private static BoundKeyValueQuery CreateKeyValueExpression(KeyValueQuerySyntax node, bool isNegated = false)
    {
        Debug.Assert(node.KeyToken.Value is not null);
        Debug.Assert(node.ValueToken.Value is not null);

        var key = node.KeyToken.Value;
        var value = node.ValueToken.Value;
        var op = node.OperatorToken.Kind switch
        {
            QuerySyntaxKind.ColonToken => KeyValueOperator.EqualTo,
            QuerySyntaxKind.EqualOperatorToken => KeyValueOperator.EqualTo,
            QuerySyntaxKind.NotEqualOperatorToken => KeyValueOperator.NotEqualTo,
            QuerySyntaxKind.LessThanOperatorToken => KeyValueOperator.LessThan,
            QuerySyntaxKind.LessThanOrEqualOperatorToken => KeyValueOperator.LessThanOrEqual,
            QuerySyntaxKind.GreaterThanOperatorToken => KeyValueOperator.GreaterThan,
            QuerySyntaxKind.GreaterThanOrEqualOperatorToken => KeyValueOperator.GreaterThanOrEqual,
            _ => throw new InvalidOperationException(),
        };

        return new BoundKeyValueQuery(isNegated, key, value, op);
    }

    /// <summary>
    /// Binds a chain of AND (or OR) nodes. The parser builds a chain as a left-leaning tree as deep as its term count,
    /// so the left spine is walked with a loop: a long query is limited by <see cref="MaxTerms"/>, not by the stack size.
    /// </summary>
    private static BoundQuery CreateChainExpression(QuerySyntax syntax)
    {
        var rightOperands = new Stack<QuerySyntax>();
        var node = syntax;
        while (node.Kind == syntax.Kind)
        {
            (node, var right) = node switch
            {
                AndQuerySyntax andQuery => (andQuery.Left, andQuery.Right),
                OrQuerySyntax orQuery => (orQuery.Left, orQuery.Right),
                _ => throw new InvalidOperationException($"Unexpected node {node.Kind}"),
            };

            rightOperands.Push(right);
        }

        var result = CreateInternal(node);
        while (rightOperands.TryPop(out var right))
        {
            var operand = CreateInternal(right);
            result = syntax.Kind is QuerySyntaxKind.AndQuery ? new BoundAndQuery(result, operand) : new BoundOrQuery(result, operand);
        }

        return result;
    }

    private static BoundNegatedQuery CreateNegatedExpression(NegatedQuerySyntax node)
    {
        return new BoundNegatedQuery(CreateInternal(node.Query));
    }

    private static BoundQuery CreateParenthesizedExpression(ParenthesizedQuerySyntax node)
    {
        return CreateInternal(node.Query);
    }

    /// <summary>Gets the operands of an AND or OR node, taking into account that negation swaps AND and OR.</summary>
    private static bool TryGetOperands(BoundQuery node, bool isNegated, [NotNullWhen(true)] out BoundQuery? left, [NotNullWhen(true)] out BoundQuery? right, out bool isAnd)
    {
        switch (node)
        {
            case BoundAndQuery andQuery:
                (left, right, isAnd) = (andQuery.Left, andQuery.Right, !isNegated);
                return true;

            case BoundOrQuery orQuery:
                (left, right, isAnd) = (orQuery.Left, orQuery.Right, isNegated);
                return true;

            default:
                (left, right, isAnd) = (null, null, false);
                return false;
        }
    }

    private static BoundQuery[][] ToDisjunctiveNormalForm(BoundQuery node, bool isNegated)
    {
        RuntimeHelpers.EnsureSufficientExecutionStack();

        while (node is BoundNegatedQuery negatedQuery)
        {
            node = negatedQuery.Query;
            isNegated = !isNegated;
        }

        if (!TryGetOperands(node, isNegated, out _, out _, out var isAnd))
            return [[isNegated ? NegateLeaf(node) : node]];

        // Collect the operands of the whole AND (or OR) chain before combining them. Distributing one binary node
        // at a time would copy the conjunctions built so far again at every level of a long chain.
        var operands = new List<BoundQuery[][]>();
        foreach (var (operand, operandIsNegated) in GetChainOperands(node, isNegated, isAnd))
        {
            operands.Add(ToDisjunctiveNormalForm(operand, operandIsNegated));
        }

        return isAnd ? Distribute(operands) : [.. operands.SelectMany(operand => operand)];
    }

    /// <summary>
    /// Gets, in order, the operands of the AND (or OR) chain rooted at <paramref name="node"/>, with negations moved
    /// onto the operands. An operand is any node that does not continue the chain.
    /// </summary>
    private static List<(BoundQuery Node, bool IsNegated)> GetChainOperands(BoundQuery node, bool isNegated, bool isAnd)
    {
        var operands = new List<(BoundQuery Node, bool IsNegated)>();
        var stack = new Stack<(BoundQuery Node, bool IsNegated)>();
        stack.Push((node, isNegated));
        while (stack.TryPop(out var item))
        {
            var (current, currentIsNegated) = item;
            while (current is BoundNegatedQuery negatedQuery)
            {
                current = negatedQuery.Query;
                currentIsNegated = !currentIsNegated;
            }

            if (TryGetOperands(current, currentIsNegated, out var left, out var right, out var currentIsAnd) && currentIsAnd == isAnd)
            {
                stack.Push((right, currentIsNegated));
                stack.Push((left, currentIsNegated));
            }
            else
            {
                operands.Add((current, currentIsNegated));
            }
        }

        return operands;
    }

    /// <summary>
    /// Combines every disjunction of each operand with every disjunction of the others:
    /// (A OR B) AND C AND (D OR E) -> (A AND C AND D) OR (A AND C AND E) OR (B AND C AND D) OR (B AND C AND E).
    /// </summary>
    private static BoundQuery[][] Distribute(List<BoundQuery[][]> operands)
    {
        // The sizes were validated by EnsureDisjunctiveNormalFormSizeIsSupported, so this cannot overflow
        var count = 1;
        foreach (var operand in operands)
        {
            count *= operand.Length;
        }

        var result = new BoundQuery[count][];
        var indices = new int[operands.Count];
        for (var i = 0; i < result.Length; i++)
        {
            var length = 0;
            for (var j = 0; j < operands.Count; j++)
            {
                length += operands[j][indices[j]].Length;
            }

            var conjunction = new BoundQuery[length];
            var offset = 0;
            for (var j = 0; j < operands.Count; j++)
            {
                var terms = operands[j][indices[j]];
                terms.CopyTo(conjunction, offset);
                offset += terms.Length;
            }

            result[i] = conjunction;

            // Advance to the next combination, the last operand changing fastest
            for (var j = operands.Count - 1; j >= 0; j--)
            {
                indices[j]++;
                if (indices[j] < operands[j].Length)
                    break;

                indices[j] = 0;
            }
        }

        return result;
    }

    private static BoundQuery NegateLeaf(BoundQuery node)
    {
        return node switch
        {
            BoundKeyValueQuery keyValue => new BoundKeyValueQuery(!keyValue.IsNegated, keyValue.Key, keyValue.Value, keyValue.Operator),
            BoundTextQuery text => new BoundTextQuery(!text.IsNegated, text.Text),
            _ => throw new ArgumentOutOfRangeException(nameof(node), $"Unexpected node {node.GetType()}"),
        };
    }

    public override string ToString()
    {
        using var stringWriter = new StringWriter();
        using (var writer = new IndentedTextWriter(stringWriter))
        {
            // Walk with an explicit stack: a long conjunction is a left-leaning tree as deep as its term count
            var stack = new Stack<(BoundQuery Node, int Indent)>();
            stack.Push((this, 0));

            while (stack.TryPop(out var item))
            {
                writer.Indent = item.Indent;
                switch (item.Node)
                {
                    case BoundKeyValueQuery keyValue:
                        writer.WriteLine($"{(keyValue.IsNegated ? "-" : "")}{keyValue.Key}{ToString(keyValue.Operator)}{keyValue.Value}");
                        break;
                    case BoundTextQuery text:
                        writer.WriteLine($"{(text.IsNegated ? "-" : "")}{text.Text}");
                        break;
                    case BoundNegatedQuery negated:
                        writer.WriteLine("NOT");
                        stack.Push((negated.Query, item.Indent + 1));
                        break;
                    case BoundAndQuery and:
                        writer.WriteLine("AND");
                        stack.Push((and.Right, item.Indent + 1));
                        stack.Push((and.Left, item.Indent + 1));
                        break;
                    case BoundOrQuery or:
                        writer.WriteLine("OR");
                        stack.Push((or.Right, item.Indent + 1));
                        stack.Push((or.Left, item.Indent + 1));
                        break;
                    default:
                        writer.WriteLine(item.Node.GetType().FullName);
                        break;
                }
            }
        }

        return stringWriter.ToString();

        static string ToString(KeyValueOperator op)
        {
            return op switch
            {
                KeyValueOperator.EqualTo => "=",
                KeyValueOperator.NotEqualTo => "<>",
                KeyValueOperator.LessThan => "<",
                KeyValueOperator.LessThanOrEqual => "<=",
                KeyValueOperator.GreaterThan => ">",
                KeyValueOperator.GreaterThanOrEqual => ">=",
                _ => op.ToString(),
            };
        }
    }
}
