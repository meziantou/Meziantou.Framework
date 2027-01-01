using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Linq.Expressions;
using System.Net;
using System.Numerics;
using System.Text;
using System.Text.RegularExpressions;
using Meziantou.Framework.Fuzzing;
using Meziantou.Framework.SimpleQueryLanguage.Binding;
using Meziantou.Framework.SimpleQueryLanguage.Ranges;
using Meziantou.Framework.SimpleQueryLanguage.Syntax;

namespace Meziantou.Framework.SimpleQueryLanguage.Fuzz;

/// <summary>
/// Parsing a query never fails (except with <see cref="QueryTooComplexException"/>), and the tokens of the syntax tree cover
/// the non-whitespace characters of the query in order. The diagnostics point at the tokens they report, and reporting
/// them does not change the tree. The disjunctive normal form of the bound query is equivalent to the syntax tree. <see cref="QueryBuilder{T}"/> and <see cref="ExpressionQueryBuilder{T}"/> evaluate a query as the
/// AND/OR/NOT combination of its terms, each term evaluated as a query of its own; compiling the expression, interpreting
/// it, and applying it to an <see cref="IQueryable{T}"/> agree. The string match modes and the enum comparisons of
/// <see cref="ExpressionQueryBuilder{T}"/> agree with the same handlers written for <see cref="QueryBuilder{T}"/>. A date is
/// only accepted when its year, its month and its day are in the query.
/// </summary>
public static partial class SimpleQueryLanguageFuzzTargets
{
    // The oracle builds one query per distinct term, and an expression is compiled three times: bound the work
    private const int MaxTerms = 64;
    private const int MaxExpressionTerms = 2048;
    private const int TruthAssignments = 4;

    // A character of the query gives at most a few lines, whose indentation is limited
    private const int MaxSyntaxTreeTextPerCharacter = 600;

    private const byte FreeTextOption = 1;
    private const byte UnhandledPropertyOption = 2;
    private const byte IgnoreCaseOption = 4;
    private const int MatchModeShift = 3;
    private const byte MatchModeOptions = 3 << MatchModeShift;

    private static readonly DateTimeOffset Now = new(2026, 3, 15, 13, 45, 30, TimeSpan.Zero);

    private static readonly QueryItem[] Items =
    [
        new(0, "John Doe", 42, Rank: 1, new DateTime(2026, 3, 15, 10, 0, 0, DateTimeKind.Utc), new DateOnly(2026, 3, 15), 4.5, IsOpen: true, QueryItemStatus.Active, ["bug", "ui"]) { Previous = QueryItemStatus.Closed, Release = new Version(1, 0), Address = IPAddress.Parse("10.0.0.1"), Code = new QueryItemCode(1) },
        new(1, Name: null, 0, Rank: null, new DateTime(2022, 1, 1, 0, 0, 0, DateTimeKind.Utc), new DateOnly(2022, 1, 1), -1, IsOpen: false, QueryItemStatus.Closed, []),
        new(2, "jane", -10, Rank: -5, new DateTime(2026, 3, 9, 0, 0, 0, DateTimeKind.Utc), new DateOnly(2026, 2, 28), double.NaN, IsOpen: true, QueryItemStatus.Pending, ["feature"]),
        new(3, "", int.MaxValue, Rank: int.MinValue, DateTime.MaxValue, DateOnly.MaxValue, double.PositiveInfinity, IsOpen: false, (QueryItemStatus)42, ["BUG"]),
        new(4, "\"quoted\" name:value", int.MinValue, Rank: 0, DateTime.MinValue, DateOnly.MinValue, 0, IsOpen: true, QueryItemStatus.Active, ["a", "b", "c"]) { Previous = QueryItemStatus.Pending, Release = new Version(2, 0, 1), Address = IPAddress.IPv6Loopback, Code = new QueryItemCode(0) },
        new(5, "JOHN", 1, Rank: 2, new DateTime(2026, 3, 1, 0, 0, 0, DateTimeKind.Utc), new DateOnly(2026, 3, 1), 2, IsOpen: false, (QueryItemStatus)(-1), ["bug"]) { Previous = (QueryItemStatus)42, Address = IPAddress.Parse("10.0.0.1"), Code = new QueryItemCode(-1) },
    ];

    private static readonly string[] QueryBuilderKeys = ["name", "age", "rank", "created", "day", "score", "price", "open", "status", "is", "tag"];
    private static readonly string[] ExpressionQueryBuilderKeys = ["name", "age", "rank", "created", "day", "score", "open", "status", "tag"];

    private static readonly string[] Tokens =
    [
        "AND", "OR", "NOT", "and", "or", "not", "and:", "or:", "-", "(", ")", ":", "=", "<", "<=", ">", ">=", "<>", "\"", "\"\"", "..", "*", " ", "\t", "\u00A0", "\u3000",
        "name", "previous", "price", "size", "total", "release", "address", "code", "age", "rank", "created", "day", "score", "open", "status", "is", "tag", "other", "today", "yesterday", "this week", "this_week", "this month",
        "last_month", "this year", "last year", "@today", "@today-1w", "@today+3d", "2026-03-15", "2022-01-01T00:00:00Z", "10:00", "true", "false", "Active",
        "Closed", "Pending", "closed", "John", "Doe", "john", "1", "-1", "0", "1.5", "1e308", "NaN", "Infinity", "2147483647", "2147483648", "1.0", "2.0.1", "10.0.0.1", "\"::1\"",
    ];

    private static IEnumerable<(string Name, byte[] Data)> GetParseSeeds() => GetSeeds(optionsMask: 0xFF);

    private static IEnumerable<(string Name, byte[] Data)> GetBuilderSeeds() => GetSeeds(optionsMask: FreeTextOption | UnhandledPropertyOption);

    private static IEnumerable<(string Name, byte[] Data)> GetExpressionBuilderSeeds() => GetSeeds(optionsMask: FreeTextOption | UnhandledPropertyOption | IgnoreCaseOption | MatchModeOptions);

    private static IEnumerable<(string Name, byte[] Data)> GetExpressionOperatorsSeeds() => GetSeeds(optionsMask: IgnoreCaseOption | MatchModeOptions);

    private const int TimeZoneHeaderLength = 14;

    /// <summary>
    /// Checks the syntax tree (token positions, kinds and values, node spans), that each term parses back alone, and that
    /// the disjunctive normal form of <see cref="BoundQuery.Create"/> has the truth value of the syntax tree for a few
    /// truth assignments of the terms (the first byte varies the assignments).
    /// </summary>
    [FuzzTarget("query-parse")]
    [FuzzSeedSource(nameof(GetParseSeeds))]
    [FuzzDictionary(nameof(Tokens))]
    internal static void Parse(byte salt, string text)
    {
        var syntax = ParseQuery(text);
        if (syntax is null)
            return;

        var terms = CheckSyntaxTree(syntax, text);
        FuzzAssert.True(syntax.ToString().Length <= (text.Length + 1) * MaxSyntaxTreeTextPerCharacter, $"The text of the syntax tree has {syntax.ToString().Length} characters for a query of length {text.Length}");
        FuzzAssert.Equal(syntax.ToString(), QuerySyntax.Parse(text).ToString(), "Parsing the same query twice gives different trees");

        var syntaxWithDiagnostics = QuerySyntax.Parse(text, out var diagnostics);
        FuzzAssert.Equal(syntax.ToString(), syntaxWithDiagnostics.ToString(), "Reporting diagnostics changes the syntax tree");
        CheckDiagnostics(text, diagnostics, allowUnknownKeys: false);
        CheckDiagnosticsMatchTree(syntax, text, diagnostics);

        // Directly before an operator, "and" and "or" are keys like any other: another key of the same length gives the same nodes at the same positions
        var renamedText = KeywordBeforeOperatorRegex().Replace(text, match => match.Length is 3 ? "abc" : "ab");
        if (renamedText != text)
        {
            var renamedSyntax = QuerySyntax.Parse(renamedText, out var renamedDiagnostics);
            FuzzAssert.Equal(GetShape(renamedSyntax), GetShape(syntax), $"{FuzzAssert.Format(text)} and {FuzzAssert.Format(renamedText)} do not have the same syntax tree");
            FuzzAssert.Equal(string.Join(", ", renamedDiagnostics.Select(diagnostic => $"{diagnostic.Code}{diagnostic.Span}")), string.Join(", ", diagnostics.Select(diagnostic => $"{diagnostic.Code}{diagnostic.Span}")), $"{FuzzAssert.Format(text)} and {FuzzAssert.Format(renamedText)} do not have the same diagnostics");
        }

        foreach (var term in terms.Take(MaxTerms))
        {
            FuzzAssert.True(IsStandalone(term) || IsContextDependentKey(term.Key), $"The term {FuzzAssert.Format(GetTermText(term))} does not parse back alone");
        }

        IReadOnlyList<IReadOnlyList<BoundQuery>> disjunctions;
        try
        {
            disjunctions = BoundQuery.Create(syntax);
        }
        catch (QueryTooComplexException)
        {
            return;
        }

        FuzzAssert.True(disjunctions.Count > 0, "The disjunctive normal form is empty");
        foreach (var conjunction in disjunctions)
        {
            FuzzAssert.True(conjunction.Count > 0, "A conjunction of the disjunctive normal form is empty");
            foreach (var bound in conjunction)
            {
                FuzzAssert.True(bound is BoundTextQuery or BoundKeyValueQuery, $"The disjunctive normal form holds a {bound.GetType().Name}");
            }
        }

        for (var i = 0; i < TruthAssignments; i++)
        {
            var assignment = (salt * TruthAssignments) + i;
            var expected = Evaluate(syntax, term => IsTrue(term, assignment));
            var actual = disjunctions.Any(conjunction => conjunction.All(bound => bound switch
            {
                BoundTextQuery textQuery => IsTrue(new Term(Key: null, KeyValueOperator.EqualTo, textQuery.Text), assignment) != textQuery.IsNegated,
                BoundKeyValueQuery keyValueQuery => IsTrue(new Term(keyValueQuery.Key, keyValueQuery.Operator, keyValueQuery.Value), assignment) != keyValueQuery.IsNegated,
                _ => throw new FuzzAssertionException($"Unexpected bound query {bound.GetType().Name}"),
            }));

            FuzzAssert.Equal(expected, actual, $"The disjunctive normal form and the syntax tree of {FuzzAssert.Format(text)} disagree (assignment {assignment})");
        }
    }

    /// <summary>
    /// Builds the query with a <see cref="QueryBuilder{T}"/> holding handlers of several kinds (the first byte toggles the free
    /// text and unhandled property handlers), and evaluates it on sample items: the result is the AND/OR/NOT combination,
    /// following the syntax tree, of each term built as a query of its own.
    /// </summary>
    [FuzzTarget("query-builder")]
    [FuzzSeedSource(nameof(GetBuilderSeeds))]
    [FuzzDictionary(nameof(Tokens))]
    internal static void Builder(byte options, string text)
    {
        var builder = CreateQueryBuilder(options);

        Query<QueryItem> query;
        try
        {
            query = builder.Build(text);
        }
        catch (QueryTooComplexException)
        {
            return;
        }

        FuzzAssert.Equal(text, query.Text, "Query.Text is not the query");
        CheckBuilderDiagnostics(text, query.Diagnostics, QueryBuilderKeys, hasUnhandledPropertyHandler: (options & UnhandledPropertyOption) != 0);
        builder.Strict = true;
        CheckStrictBuild(text, query.Diagnostics, () => builder.Build(text).Diagnostics);
        builder.Strict = false;

        var oracle = CreateOracle(text, term => builder.Build(GetTermText(term)).Evaluate);
        foreach (var item in Items)
        {
            var actual = query.Evaluate(item);
            if (oracle is not null)
            {
                FuzzAssert.Equal(oracle(item), actual, $"{FuzzAssert.Format(text)} and the combination of its terms disagree on item {item.Id}");
            }
        }
    }

    /// <summary>
    /// Builds the query with an <see cref="ExpressionQueryBuilder{T}"/> (the first byte toggles the free text and unhandled
    /// property handlers, and selects the case sensitivity and the match mode of a string handler). The compiled expression, the interpreted expression
    /// and <see cref="ExpressionQuery{T}.Apply"/> agree, and match the AND/OR/NOT combination of the terms built alone.
    /// </summary>
    [FuzzTarget("query-expression")]
    [FuzzSeedSource(nameof(GetExpressionBuilderSeeds))]
    [FuzzDictionary(nameof(Tokens))]
    internal static void ExpressionBuilder(byte options, string text)
    {
        var builder = CreateExpressionQueryBuilder(options);

        ExpressionQuery<QueryItem> query;
        try
        {
            query = builder.Build(text);
        }
        catch (QueryTooComplexException)
        {
            return;
        }

        FuzzAssert.Equal(text, query.Text, "ExpressionQuery.Text is not the query");
        CheckBuilderDiagnostics(text, query.Diagnostics, ExpressionQueryBuilderKeys, hasUnhandledPropertyHandler: (options & UnhandledPropertyOption) != 0);
        builder.Strict = true;
        CheckStrictBuild(text, query.Diagnostics, () => builder.Build(text).Diagnostics);
        builder.Strict = false;

        FuzzAssert.Equal(string.IsNullOrWhiteSpace(text), query.Predicate is null, "The predicate is null for a query that is not empty, or the reverse");
        if (query.Predicate is null)
        {
            FuzzAssert.Equal(Items.Length, query.Apply(Items.AsQueryable()).Count(), "An empty query filters items");
            return;
        }

        // Compiling a large expression is slow
        if (CountTerms(text) > MaxExpressionTerms)
            return;

        CheckExpressionSize(query.Predicate, text);

        var compiled = query.Predicate.Compile();
        var interpreted = query.Predicate.Compile(preferInterpretation: true);
        var applied = query.Apply(Items.AsQueryable()).ToHashSet();
        var oracle = CreateOracle(text, term => builder.Build(GetTermText(term)).Predicate!.Compile(preferInterpretation: true));
        foreach (var item in Items)
        {
            var actual = compiled(item);
            FuzzAssert.Equal(actual, interpreted(item), $"The compiled and interpreted expressions of {FuzzAssert.Format(text)} disagree on item {item.Id}");
            FuzzAssert.Equal(actual, applied.Contains(item), $"The compiled expression and Apply of {FuzzAssert.Format(text)} disagree on item {item.Id}");
            if (oracle is not null)
            {
                FuzzAssert.Equal(oracle(item), actual, $"{FuzzAssert.Format(text)} and the combination of its terms disagree on item {item.Id}");
            }
        }
    }

    /// <summary>Gets the kind and the position of each node and token of the tree.</summary>
    private static string GetShape(QuerySyntax root)
    {
        var result = new StringBuilder();
        var stack = new Stack<QueryNodeOrToken>();
        stack.Push(root);
        while (stack.TryPop(out var current))
        {
            result.Append(current.Kind).Append(current.Span).Append(' ');
            foreach (var child in current.GetChildren())
            {
                stack.Push(child);
            }
        }

        return result.ToString();
    }

    /// <summary>
    /// Checks that the diagnostics are sorted, within the query, and point at the text they report: a ')' for an unmatched
    /// parenthesis, a keyword for a missing operand, an operator after a key for a missing value, ...
    /// </summary>
    private static void CheckDiagnostics(string text, IReadOnlyList<QueryDiagnostic> diagnostics, bool allowUnknownKeys)
    {
        var previousStart = 0;
        foreach (var diagnostic in diagnostics)
        {
            var span = diagnostic.Span;
            FuzzAssert.True(span.Start >= 0 && span.Length > 0 && span.End <= text.Length, $"The span {span} of the diagnostic {diagnostic.Code} is outside the query of length {text.Length}");
            FuzzAssert.True(span.Start >= previousStart, $"The diagnostic {diagnostic} is before the previous one, which starts at {previousStart}");
            FuzzAssert.True(!string.IsNullOrEmpty(diagnostic.Message), $"The diagnostic {diagnostic.Code} has no message");
            previousStart = span.Start;

            var spanText = text.Substring(span.Start, span.Length);
            switch (diagnostic.Code)
            {
                case QueryDiagnosticCode.UnmatchedCloseParenthesis:
                    FuzzAssert.Equal(")", spanText, "An unmatched parenthesis is not a ')'");
                    break;

                case QueryDiagnosticCode.MissingCloseParenthesis:
                    FuzzAssert.Equal("(", spanText, "An unclosed parenthesis is not a '('");
                    break;

                case QueryDiagnosticCode.EmptyParentheses:
                    FuzzAssert.True(spanText.Length >= 2 && spanText[0] == '(' && spanText[^1] == ')' && spanText.AsSpan(1, spanText.Length - 2).IsWhiteSpace(), $"The empty parentheses {FuzzAssert.Format(spanText)} are not '(' and ')' around whitespace");
                    break;

                case QueryDiagnosticCode.MissingOperand:
                    FuzzAssert.True(spanText is "-" || spanText.Equals("and", StringComparison.OrdinalIgnoreCase) || spanText.Equals("or", StringComparison.OrdinalIgnoreCase) || spanText.Equals("not", StringComparison.OrdinalIgnoreCase), $"The operator without operand {FuzzAssert.Format(spanText)} is not AND, OR, NOT or '-'");
                    break;

                case QueryDiagnosticCode.MissingValue:
                    FuzzAssert.True(spanText is ":" or "=" or "<" or "<=" or ">" or ">=" or "<>", $"The operator without value {FuzzAssert.Format(spanText)} is not an operator");
                    FuzzAssert.True(span.Start > 0 && !char.IsWhiteSpace(text[span.Start - 1]), "The operator without value does not follow a key");
                    FuzzAssert.True(span.End == text.Length || char.IsWhiteSpace(text[span.End]) || text[span.End] is '(' or ')' or '=' or '<' or '>', "The operator without value is followed by a value");
                    break;

                case QueryDiagnosticCode.UnterminatedQuotedText:
                    FuzzAssert.True(spanText[0] == '"', "The unterminated quoted text does not start with a quote");
                    FuzzAssert.Equal(text.Length, span.End, "The unterminated quoted text does not end the query");
                    break;

                case QueryDiagnosticCode.UnknownKey:
                    FuzzAssert.True(allowUnknownKeys, "QuerySyntax.Parse reports an unknown key");
                    break;

                default:
                    FuzzAssert.Fail($"Unexpected diagnostic code {diagnostic.Code}");
                    break;
            }
        }

        if (!text.Contains('(', StringComparison.Ordinal) && !text.Contains(')', StringComparison.Ordinal))
        {
            FuzzAssert.False(diagnostics.Any(diagnostic => diagnostic.Code is QueryDiagnosticCode.UnmatchedCloseParenthesis or QueryDiagnosticCode.MissingCloseParenthesis or QueryDiagnosticCode.EmptyParentheses), "A query without parentheses has a parenthesis diagnostic");
        }

        if (!text.Contains('"', StringComparison.Ordinal))
        {
            FuzzAssert.False(diagnostics.Any(diagnostic => diagnostic.Code is QueryDiagnosticCode.UnterminatedQuotedText), "A query without quotes has an unterminated quoted text");
        }
    }

    /// <summary>
    /// Checks that what the lenient parser reads differently from what was typed is reported: without a parenthesis diagnostic,
    /// no parenthesis is text and every group is closed; without a missing operand, no keyword is text; without a missing
    /// value, every key has a value.
    /// </summary>
    private static void CheckDiagnosticsMatchTree(QuerySyntax root, string text, IReadOnlyList<QueryDiagnostic> diagnostics)
    {
        var hasParenthesisDiagnostic = diagnostics.Any(diagnostic => diagnostic.Code is QueryDiagnosticCode.UnmatchedCloseParenthesis or QueryDiagnosticCode.MissingCloseParenthesis or QueryDiagnosticCode.EmptyParentheses);
        var hasMissingOperand = diagnostics.Any(diagnostic => diagnostic.Code is QueryDiagnosticCode.MissingOperand);
        var hasMissingValue = diagnostics.Any(diagnostic => diagnostic.Code is QueryDiagnosticCode.MissingValue);

        var stack = new Stack<QuerySyntax>();
        stack.Push(root);
        while (stack.TryPop(out var node))
        {
            switch (node)
            {
                case TextQuerySyntax { TextToken: { Kind: QuerySyntaxKind.TextToken } token }:
                    var tokenText = token.Text;
                    if (tokenText is "(" or ")")
                    {
                        FuzzAssert.True(hasParenthesisDiagnostic, $"The parenthesis at {token.Span} of {FuzzAssert.Format(text)} is text without a diagnostic");
                    }

                    if (tokenText is "-" || tokenText.Equals("and", StringComparison.OrdinalIgnoreCase) || tokenText.Equals("or", StringComparison.OrdinalIgnoreCase) || tokenText.Equals("not", StringComparison.OrdinalIgnoreCase))
                    {
                        FuzzAssert.True(hasMissingOperand, $"The operator at {token.Span} of {FuzzAssert.Format(text)} is text without a diagnostic");
                    }

                    break;

                case KeyValueQuerySyntax keyValue:
                    if (keyValue.ValueToken.Span.Length == 0)
                    {
                        FuzzAssert.True(hasMissingValue, $"The key at {keyValue.KeyToken.Span} of {FuzzAssert.Format(text)} has no value and no diagnostic");
                    }

                    break;

                case ParenthesizedQuerySyntax parenthesized:
                    if (parenthesized.CloseParenthesisToken.Span.Length == 0)
                    {
                        FuzzAssert.True(hasParenthesisDiagnostic, $"The parenthesis at {parenthesized.OpenParenthesisToken.Span} of {FuzzAssert.Format(text)} is not closed and has no diagnostic");
                    }

                    stack.Push(parenthesized.Query);
                    break;

                default:
                    foreach (var child in node.GetChildren())
                    {
                        if (child is QuerySyntax childNode)
                        {
                            stack.Push(childNode);
                        }
                    }

                    break;
            }
        }
    }

    /// <summary>
    /// Checks the diagnostics of a built query: the syntax diagnostics of <see cref="QuerySyntax.Parse(string, out IReadOnlyList{QueryDiagnostic})"/>,
    /// and an unknown key for each key-value query whose key has no handler, unless an unhandled property handler takes them.
    /// </summary>
    private static void CheckBuilderDiagnostics(string text, IReadOnlyList<QueryDiagnostic> diagnostics, string[] knownKeys, bool hasUnhandledPropertyHandler)
    {
        CheckDiagnostics(text, diagnostics, allowUnknownKeys: true);
        if (string.IsNullOrWhiteSpace(text))
        {
            FuzzAssert.Equal(0, diagnostics.Count, "An empty query has diagnostics");
            return;
        }

        var syntax = QuerySyntax.Parse(text, out var syntaxDiagnostics);
        FuzzAssert.Equal(FormatDiagnostics(syntaxDiagnostics), FormatDiagnostics(diagnostics.Where(diagnostic => diagnostic.Code is not QueryDiagnosticCode.UnknownKey)), $"The builder and the parser report different syntax diagnostics for {FuzzAssert.Format(text)}");

        var expectedUnknownKeys = new List<string>();
        if (!hasUnhandledPropertyHandler)
        {
            var stack = new Stack<QuerySyntax>();
            stack.Push(syntax);
            while (stack.TryPop(out var node))
            {
                if (node is KeyValueQuerySyntax keyValue)
                {
                    if (!knownKeys.Contains(keyValue.KeyToken.Text, StringComparer.OrdinalIgnoreCase))
                    {
                        expectedUnknownKeys.Add(keyValue.KeyToken.Span.ToString());
                    }

                    continue;
                }

                var children = node.GetChildren();
                for (var i = children.Length - 1; i >= 0; i--)
                {
                    if (children[i] is QuerySyntax childNode)
                    {
                        stack.Push(childNode);
                    }
                }
            }
        }

        var unknownKeys = diagnostics.Where(diagnostic => diagnostic.Code is QueryDiagnosticCode.UnknownKey).Select(diagnostic => diagnostic.Span.ToString()).ToList();
        FuzzAssert.Equal(string.Join(", ", expectedUnknownKeys), string.Join(", ", unknownKeys), $"The unknown keys of {FuzzAssert.Format(text)} are not the keys without a handler");
    }

    /// <summary>A strict build throws <see cref="InvalidQueryException"/> with the diagnostics of the lenient build, and only when there are some.</summary>
    private static void CheckStrictBuild(string text, IReadOnlyList<QueryDiagnostic> lenientDiagnostics, Func<IReadOnlyList<QueryDiagnostic>> buildStrict)
    {
        try
        {
            var diagnostics = buildStrict();
            FuzzAssert.Equal(0, lenientDiagnostics.Count, $"The strict build of {FuzzAssert.Format(text)} does not throw although the query has diagnostics");
            FuzzAssert.Equal(0, diagnostics.Count, "A strict build returns a query with diagnostics");
        }
        catch (InvalidQueryException ex)
        {
            FuzzAssert.True(lenientDiagnostics.Count > 0, $"The strict build of {FuzzAssert.Format(text)} throws although the query has no diagnostics");
            FuzzAssert.Equal(text, ex.Query, "InvalidQueryException.Query is not the query");
            FuzzAssert.Equal(FormatDiagnostics(lenientDiagnostics), FormatDiagnostics(ex.Diagnostics), "The strict and lenient builds report different diagnostics");
        }
    }

    private static string FormatDiagnostics(IEnumerable<QueryDiagnostic> diagnostics) => string.Join(", ", diagnostics.Select(diagnostic => $"{diagnostic.Code}{diagnostic}"));

    /// <summary>
    /// Builds date keywords with a time zone and a current instant read from the first bytes (a base offset, an optional
    /// daylight saving time rule whose transitions can skip or repeat midnight, and the ticks of the instant), and builds the
    /// rest of the input as a query. <c>today</c> spans from the first instant of the local day to the first instant of the
    /// next one, contains the current instant, and agrees with <c>yesterday</c>, <c>@today</c>, <c>@today-1d</c>,
    /// <c>@today+1d</c>, and with the <see cref="DateTime"/> and <see cref="DateOnly"/> forms of the same keywords.
    /// </summary>
    [FuzzTarget("query-time-zone")]
    [FuzzSeedSource(nameof(GetTimeZoneSeeds))]
    [FuzzDictionary(nameof(Tokens))]
    internal static void TimeZoneDates(ReadOnlySpan<byte> data)
    {
        if (data.Length < TimeZoneHeaderLength)
            return;

        var timeZone = CreateTimeZone(data[..6]);
        var ticks = (long)(BitConverter.ToUInt64(data[6..TimeZoneHeaderLength]) % (ulong)(DateTimeOffset.MaxValue.UtcTicks + 1));
        var now = new DateTimeOffset(ticks, TimeSpan.Zero);
        var text = FuzzText.Decode(data[TimeZoneHeaderLength..]);
        var timeProvider = new FixedTimeProvider(now);

        RangeSyntax<DateTimeOffset>? offsetRange = null;
        RangeSyntax<DateTime>? dateTimeRange = null;
        RangeSyntax<DateOnly>? dateOnlyRange = null;
        var builder = new QueryBuilder<QueryItem>(timeProvider, timeZone);
        builder.AddRangeHandler<DateTimeOffset>("offset", (_, range) => { offsetRange = range; return true; });
        builder.AddRangeHandler<DateTime>("created", (_, range) => { dateTimeRange = range; return true; });
        builder.AddRangeHandler<DateOnly>("day", (_, range) => { dateOnlyRange = range; return true; });

        try
        {
            var query = builder.Build(text);
            foreach (var item in Items)
            {
                _ = query.Evaluate(item);
            }
        }
        catch (QueryTooComplexException)
        {
        }

        var expressionBuilder = new ExpressionQueryBuilder<QueryItem>(timeProvider, timeZone);
        expressionBuilder.AddHandler<DateTime>("created", item => item.Created);
        expressionBuilder.AddHandler<DateOnly>("day", item => item.Day);
        try
        {
            _ = expressionBuilder.Build(text).Apply(Items.AsQueryable()).Count();
        }
        catch (QueryTooComplexException)
        {
        }

        RangeSyntax<T>? Get<T>(string query, Func<RangeSyntax<T>?> captured)
        {
            offsetRange = null;
            dateTimeRange = null;
            dateOnlyRange = null;
            _ = builder.Build(query).Evaluate(Items[0]);
            return captured();
        }

        // The local date, computed from the offset of the zone at that instant
        long localTicks;
        bool isAmbiguous;
        try
        {
            localTicks = now.UtcTicks + timeZone.GetUtcOffset(now).Ticks;
            isAmbiguous = timeZone.IsAmbiguousTime(now);
        }
        catch (ArgumentOutOfRangeException)
        {
            // TimeZoneInfo can overflow close to the bounds of DateTime
            return;
        }

        if (localTicks < DateTime.MinValue.Ticks || localTicks > DateTime.MaxValue.Ticks)
            return;

        var today = DateOnly.FromDateTime(new DateTime(localTicks, DateTimeKind.Unspecified));
        var zone = $"{timeZone.ToSerializedString()} at {now.UtcTicks}";

        if (today > DateOnly.MinValue && today < DateOnly.MaxValue)
        {
            var dates = Get("day:today", () => dateOnlyRange);
            FuzzAssert.True(dates is not null, $"day:today is not a range in {zone}");
            FuzzAssert.True(dates.IsInRange(today) && !dates.IsInRange(today.AddDays(-1)) && !dates.IsInRange(today.AddDays(1)), $"day:today is not the local date {today} in {zone}");

            var relative = Get("day:@today", () => dateOnlyRange);
            FuzzAssert.True(relative is not null && relative.IsInRange(today) && !relative.IsInRange(today.AddDays(-1)), $"day:@today is not the local date {today} in {zone}");
        }

        if (today == DateOnly.MinValue || today == DateOnly.MaxValue)
            return;

        var start = FirstInstantOf(today, timeZone);
        var end = FirstInstantOf(today.AddDays(1), timeZone);
        var yesterdayStart = FirstInstantOf(today.AddDays(-1), timeZone);
        if (start is not { } startValue || end is not { } endValue)
            return;

        FuzzAssert.True(startValue <= now, $"The oracle start of today {startValue:O} is after {now:O} in {zone}");

        // When clocks go back across midnight, the local date goes back too: a day ends at the first midnight of the next one
        if (!isAmbiguous)
        {
            FuzzAssert.True(now < endValue, $"The oracle end of today {endValue:O} is before {now:O} in {zone}");
        }

        var todayRange = Get("offset:today", () => offsetRange);
        FuzzAssert.True(todayRange is not null, $"offset:today is not a range in {zone}");
        FuzzAssert.True(todayRange.IsInRange(startValue), $"offset:today does not contain its first instant {startValue:O} in {zone}");
        FuzzAssert.True(todayRange.IsInRange(endValue.AddTicks(-1)), $"offset:today does not contain its last instant before {endValue:O} in {zone}");
        FuzzAssert.False(todayRange.IsInRange(endValue), $"offset:today contains the first instant of tomorrow {endValue:O} in {zone}");
        if (startValue.UtcTicks > DateTimeOffset.MinValue.UtcTicks)
        {
            FuzzAssert.False(todayRange.IsInRange(startValue.AddTicks(-1)), $"offset:today contains the instant before {startValue:O} in {zone}");
        }

        var relativeToday = Get("offset:@today", () => offsetRange);
        FuzzAssert.True(relativeToday is not null && relativeToday.IsInRange(startValue) && !relativeToday.IsInRange(startValue.AddTicks(1)), $"offset:@today is not {startValue:O} in {zone}");

        var relativeTomorrow = Get("offset:@today+1d", () => offsetRange);
        FuzzAssert.True(relativeTomorrow is not null && relativeTomorrow.IsInRange(endValue), $"offset:@today+1d is not {endValue:O} in {zone}");

        var dateTimes = Get("created:today", () => dateTimeRange);
        FuzzAssert.True(dateTimes is not null && dateTimes.IsInRange(startValue.UtcDateTime) && !dateTimes.IsInRange(endValue.UtcDateTime), $"created:today does not match offset:today in {zone}");

        if (yesterdayStart is { } yesterdayValue)
        {
            var yesterday = Get("offset:yesterday", () => offsetRange);
            FuzzAssert.True(yesterday is not null && yesterday.IsInRange(yesterdayValue) && !yesterday.IsInRange(startValue), $"offset:yesterday is not [{yesterdayValue:O}, {startValue:O}) in {zone}");

            var relativeYesterday = Get("offset:@today-1d", () => offsetRange);
            FuzzAssert.True(relativeYesterday is not null && relativeYesterday.IsInRange(yesterdayValue), $"offset:@today-1d is not {yesterdayValue:O} in {zone}");
        }
    }

    /// <summary>
    /// The oracle of the start of a day: the first instant whose local date is not before <paramref name="date"/>, found by
    /// stepping through the instants within 15 hours of midnight read as UTC. The offsets of the fuzzed zones, and the
    /// instants of their transitions, are multiples of 15 minutes, so the steps cannot miss it.
    /// </summary>
    private static DateTimeOffset? FirstInstantOf(DateOnly date, TimeZoneInfo timeZone)
    {
        var midnight = date.ToDateTime(TimeOnly.MinValue).Ticks;
        var step = TimeSpan.FromMinutes(15).Ticks;
        var skipped = false;
        for (var ticks = midnight - TimeSpan.FromHours(15).Ticks; ticks <= midnight + TimeSpan.FromHours(15).Ticks; ticks += step)
        {
            if (ticks < DateTimeOffset.MinValue.UtcTicks || ticks > DateTimeOffset.MaxValue.UtcTicks)
            {
                skipped = true;
                continue;
            }

            TimeSpan offset;
            try
            {
                offset = timeZone.GetUtcOffset(new DateTime(ticks, DateTimeKind.Utc));
            }
            catch (ArgumentOutOfRangeException)
            {
                // TimeZoneInfo can overflow close to the bounds of DateTime
                return null;
            }

            if (ticks + offset.Ticks >= midnight)
            {
                // The day starts before the first instant that can be represented
                if (skipped && ticks - step < DateTimeOffset.MinValue.UtcTicks)
                    return null;

                // The local time must be a date of its own for the instant to be representable with its offset
                if (ticks + offset.Ticks > DateTime.MaxValue.Ticks)
                    return null;

                return new DateTimeOffset(ticks, TimeSpan.Zero).ToOffset(offset);
            }
        }

        return null;
    }

    /// <summary>
    /// A zone whose base offset is a multiple of 15 minutes, with a daylight saving time rule when the second byte is odd:
    /// its delta (30 or 60 minutes), and the month, day and hour of both transitions, come from the other bytes. An hour of 0 moves clocks at midnight.
    /// </summary>
    private static TimeZoneInfo CreateTimeZone(ReadOnlySpan<byte> data)
    {
        var baseOffset = TimeSpan.FromMinutes(((data[0] % 113) - 56) * 15);
        if ((data[1] & 1) == 0)
            return TimeZoneInfo.CreateCustomTimeZone("Fuzz", baseOffset, "Fuzz", "Fuzz");

        // Up to one hour, so that clocks going back at 1:00 do not go back to the previous day: the start of a day is then the only instant the local date changes to it
        var delta = TimeSpan.FromMinutes((((data[1] >> 1) & 1) + 1) * 30);
        if (baseOffset + delta > TimeSpan.FromHours(14))
        {
            baseOffset -= delta;
        }

        try
        {
            var start = TimeZoneInfo.TransitionTime.CreateFixedDateRule(new DateTime(1, 1, 1, data[2] % 24, 0, 0), (data[3] % 12) + 1, (data[4] % 28) + 1);
            var end = TimeZoneInfo.TransitionTime.CreateFixedDateRule(new DateTime(1, 1, 1, (data[2] >> 3) % 24, 0, 0), (data[5] % 12) + 1, ((data[5] >> 4) % 28) + 1);
            var rule = TimeZoneInfo.AdjustmentRule.CreateAdjustmentRule(DateTime.MinValue.Date, DateTime.MaxValue.Date, delta, start, end);
            return TimeZoneInfo.CreateCustomTimeZone("Fuzz", baseOffset, "Fuzz", "Standard", "Daylight", [rule]);
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidTimeZoneException)
        {
            return TimeZoneInfo.CreateCustomTimeZone("Fuzz", baseOffset, "Fuzz", "Fuzz");
        }
    }

    private static IEnumerable<(string Name, byte[] Data)> GetTimeZoneSeeds()
    {
        // Zones: UTC, UTC-8, UTC+14, UTC-14, zones whose clocks skip or repeat midnight, and one that moves clocks at 6:00
        (string Name, byte[] Zone)[] zones =
        [
            ("utc", [56, 0, 0, 0, 0, 0]),
            ("utc-8", [24, 0, 0, 0, 0, 0]),
            ("utc+14", [112, 0, 0, 0, 0, 0]),
            ("utc-14", [0, 0, 0, 0, 0, 0]),
            ("skip-midnight", [44, 3, 0, 2, 14, 9]),
            ("repeat-midnight", [44, 3, 8, 2, 14, 9]),
            ("skip-hour-at-6", [80, 3, 6, 9, 0, 3]),
        ];

        DateTimeOffset[] instants =
        [
            Now,
            new(2026, 3, 15, 3, 30, 0, TimeSpan.Zero),
            new(2026, 10, 1, 2, 30, 0, TimeSpan.Zero),
            new(2026, 12, 31, 23, 0, 0, TimeSpan.Zero),
            DateTimeOffset.MinValue,
            DateTimeOffset.MaxValue,
        ];

        string[] queries = ["created:today", "day:this_week offset:last_month", "created:yesterday OR created>=@today-1w", "offset:this_year day:last_year", "day:@today-2147483647d"];

        var index = 0;
        foreach (var (name, zone) in zones)
        {
            foreach (var instant in instants)
            {
                var query = queries[index % queries.Length];
                byte[] header = [.. zone, .. BitConverter.GetBytes((ulong)instant.UtcTicks)];
                yield return FuzzSeed.FromText(string.Create(CultureInfo.InvariantCulture, $"{index:D3}-{name}"), header, query);
                index++;
            }
        }
    }

    /// <summary>
    /// Builds the query with an <see cref="ExpressionQueryBuilder{T}"/> holding a string handler (the first byte selects its
    /// case sensitivity and match mode), and enum, nullable, number, date and equality-only handlers, and with a <see cref="QueryBuilder{T}"/> whose handlers do the same
    /// in memory: an enum range compares with <see cref="Comparer{T}.Default"/>, which orders the numeric values. The compiled
    /// expression, the interpreted expression and <see cref="ExpressionQuery{T}.Apply"/> agree with the AND/OR/NOT combination
    /// of the terms evaluated by <see cref="QueryBuilder{T}"/>.
    /// </summary>
    [FuzzTarget("query-expression-operators")]
    [FuzzSeedSource(nameof(GetExpressionOperatorsSeeds))]
    [FuzzDictionary(nameof(Tokens))]
    internal static void ExpressionOperators(byte options, string text)
    {
        var matchMode = GetMatchMode(options);
        StringComparison? comparisonType = (options & IgnoreCaseOption) != 0 ? StringComparison.OrdinalIgnoreCase : null;

        var builder = new ExpressionQueryBuilder<QueryItem>(new FixedTimeProvider(Now));
        builder.AddHandler("name", item => item.Name, matchMode, comparisonType);
        builder.AddHandler<QueryItemStatus>("status", item => item.Status);
        builder.AddHandler<QueryItemStatus?>("previous", item => item.Previous);
        builder.AddHandler<int?>("rank", item => item.Rank);
        builder.AddHandler<double>("score", item => item.Score);
        builder.AddHandler<DateTime>("created", item => item.Created);
        builder.AddHandler<nint>("size", item => item.Age);
        builder.AddHandler<BigInteger>("total", item => item.Age);
        builder.AddHandler<Version?>("release", item => item.Release);

        // A class and a struct without an equality operator
        builder.AddHandler<IPAddress?>("address", item => item.Address);
        builder.AddHandler<QueryItemCode?>("code", item => item.Code);

        var reference = new QueryBuilder<QueryItem>(new FixedTimeProvider(Now));
        // Without a comparison, the builder emits string.StartsWith(string) and string.EndsWith(string), which use the current culture
#pragma warning disable MFGS0001 // Both builders compare with the current culture, so their agreement does not depend on ICU
        var referenceComparison = comparisonType ?? (matchMode is StringMatchMode.StartsWith or StringMatchMode.EndsWith ? StringComparison.CurrentCulture : StringComparison.Ordinal);
#pragma warning restore MFGS0001
        reference.AddHandler("name", (item, value) => MatchesString(item.Name, value, matchMode, referenceComparison));
        reference.AddRangeHandler<QueryItemStatus>("status", (item, range) => range.IsInRange(item.Status));
        reference.AddRangeHandler<QueryItemStatus?>("previous", (item, range) => range.IsInRange(item.Previous));
        reference.AddRangeHandler<int?>("rank", (item, range) => range.IsInRange(item.Rank));

        // NaN equals NaN in memory, but not with the == operator that the expression uses
        reference.AddRangeHandler<double>("score", (item, range) => !double.IsNaN(item.Score) && range.IsInRange(item.Score));
        reference.AddRangeHandler<DateTime>("created", (item, range) => range.IsInRange(item.Created));
        reference.AddRangeHandler<nint>("size", (item, range) => range.IsInRange(item.Age));
        reference.AddRangeHandler<BigInteger>("total", (item, range) => range.IsInRange(item.Age));
        reference.AddRangeHandler<Version?>("release", (item, range) => range.IsInRange(item.Release));
        reference.AddHandler<IPAddress?>("address", (item, value) => EqualityComparer<IPAddress?>.Default.Equals(item.Address, value));
        reference.AddHandler<QueryItemCode?>("code", (item, value) => EqualityComparer<QueryItemCode?>.Default.Equals(item.Code, value));

        ExpressionQuery<QueryItem> query;
        try
        {
            query = builder.Build(text);
        }
        catch (QueryTooComplexException)
        {
            return;
        }

        if (query.Predicate is null || CountTerms(text) > MaxExpressionTerms)
            return;

        CheckExpressionSize(query.Predicate, text);

        var oracle = CreateOracle(text, term => reference.Build(GetTermText(term)).Evaluate);

        var compiled = query.Predicate.Compile();
        var interpreted = query.Predicate.Compile(preferInterpretation: true);
        var applied = query.Apply(Items.AsQueryable()).ToHashSet();
        foreach (var item in Items)
        {
            var actual = compiled(item);
            FuzzAssert.Equal(actual, interpreted(item), $"The compiled and interpreted expressions of {FuzzAssert.Format(text)} disagree on item {item.Id}");
            FuzzAssert.Equal(actual, applied.Contains(item), $"The compiled expression and Apply of {FuzzAssert.Format(text)} disagree on item {item.Id}");
            if (oracle is not null)
            {
                FuzzAssert.Equal(oracle(item), actual, $"ExpressionQueryBuilder ({matchMode}, {comparisonType}) and QueryBuilder disagree on {FuzzAssert.Format(text)} for item {item.Id}");
            }
        }
    }

    /// <summary>
    /// Checks that each term of the query is in the expression once, and that the depth of its AND and OR operators stays small:
    /// LINQ providers recurse through it.
    /// </summary>
    private static void CheckExpressionSize(Expression<Func<QueryItem, bool>> predicate, string text)
    {
        var count = 1;
        var maxDepth = 0;
        var stack = new Stack<(Expression Expression, int Depth)>();
        stack.Push((predicate.Body, 0));
        while (stack.TryPop(out var item))
        {
            // The range of a term is an AND of two comparisons, and of a null check for a reference type, and a string term is an AND
            // of a null check and a comparison
            if (item.Expression is BinaryExpression { NodeType: ExpressionType.AndAlso or ExpressionType.OrElse } binary)
            {
                count++;
                maxDepth = Math.Max(maxDepth, item.Depth + 1);
                stack.Push((binary.Left, item.Depth + 1));
                stack.Push((binary.Right, item.Depth + 1));
            }
        }

        var termCount = CountTerms(text);
        FuzzAssert.True(count <= termCount * 3, $"The expression of {FuzzAssert.Format(text)} has {count} operands for {termCount} terms");
        FuzzAssert.True(maxDepth <= 250, $"The depth of the expression of {FuzzAssert.Format(text)} is {maxDepth}");
    }

    private static int CountTerms(string text)
    {
        var count = 0;
        var stack = new Stack<QuerySyntax>();
        stack.Push(QuerySyntax.Parse(text));
        while (stack.TryPop(out var node))
        {
            if (node is TextQuerySyntax or KeyValueQuerySyntax)
            {
                count++;
                continue;
            }

            foreach (var child in node.GetChildren())
            {
                if (child is QuerySyntax childNode)
                {
                    stack.Push(childNode);
                }
            }
        }

        return count;
    }

    /// <summary>
    /// Uses the input as the value of date terms. A date that is accepted has its year and its day in the text, so nothing comes
    /// from the system clock, and the day it is in is a range that holds it. A month, <c>yyyy-MM</c>, is the range of all its instants.
    /// </summary>
    [FuzzTarget("query-dates")]
    [FuzzSeedSource(nameof(GetDateSeeds))]
    [FuzzDictionary(nameof(DateTokens))]
    internal static void Dates(string text)
    {
        // The relative dates and the keywords depend on the current time of the builder: see TimeZoneDates
        if (text.Contains('@', StringComparison.Ordinal) || text.Contains("..", StringComparison.Ordinal))
            return;

        DateTime? dateTime = null;
        DateTimeOffset? dateTimeOffset = null;
        DateOnly? dateOnly = null;
        RangeSyntax<DateTime>? dateTimeRange = null;
        RangeSyntax<DateTimeOffset>? dateTimeOffsetRange = null;
        RangeSyntax<DateOnly>? dateOnlyRange = null;
        var builder = new QueryBuilder<QueryItem>(new FixedTimeProvider(Now));
        builder.AddHandler<DateTime>("a", (_, value) => { dateTime = value; return false; });
        builder.AddHandler<DateTimeOffset>("b", (_, value) => { dateTimeOffset = value; return false; });
        builder.AddHandler<DateOnly>("c", (_, value) => { dateOnly = value; return false; });
        builder.AddRangeHandler<DateTime>("d", (_, range) => { dateTimeRange = range; return false; });
        builder.AddRangeHandler<DateTimeOffset>("e", (_, range) => { dateTimeOffsetRange = range; return false; });
        builder.AddRangeHandler<DateOnly>("f", (_, range) => { dateOnlyRange = range; return false; });

        var value = "\"" + text.Replace("\"", "\"\"", StringComparison.Ordinal) + "\"";
        _ = builder.Build(string.Join(" OR ", ((string[])["a", "b", "c", "d", "e", "f"]).Select(key => key + ":" + value))).Evaluate(Items[0]);

        // The offset can move the value before the first instant or after the last one: only DateTimeOffset rejects it
        if (dateTime is not { } instant || (instant > DateTime.MinValue.AddDays(1) && instant < DateTime.MaxValue.AddDays(-1)))
        {
            FuzzAssert.Equal(dateTime.HasValue, dateTimeOffset.HasValue, $"DateTime and DateTimeOffset do not accept the same values: {FuzzAssert.Format(text)}");
        }

        if (dateTime is { } dateTimeValue && dateTimeOffset is { } dateTimeOffsetValue)
        {
            CheckDateIsInText(text, dateTimeValue);
            FuzzAssert.Equal(dateTimeValue, dateTimeOffsetValue.UtcDateTime, $"DateTime and DateTimeOffset disagree on {FuzzAssert.Format(text)}");
            FuzzAssert.True(dateTimeRange is not null && dateTimeRange.IsInRange(dateTimeValue), $"The range of {FuzzAssert.Format(text)} does not hold its DateTime");
            FuzzAssert.True(dateTimeOffsetRange is not null && dateTimeOffsetRange.IsInRange(dateTimeOffsetValue), $"The range of {FuzzAssert.Format(text)} does not hold its DateTimeOffset");
        }

        if (dateOnly is { } dateOnlyValue)
        {
            CheckDateIsInText(text, dateOnlyValue.ToDateTime(TimeOnly.MinValue));
            FuzzAssert.True(dateOnlyRange is not null && dateOnlyRange.IsInRange(dateOnlyValue), $"The range of {FuzzAssert.Format(text)} does not hold its DateOnly");
        }

        var month = MonthRegex().Match(text);
        if (month.Success && int.Parse(month.Groups["year"].ValueSpan, CultureInfo.InvariantCulture) is > 0 and var year && int.Parse(month.Groups["month"].ValueSpan, CultureInfo.InvariantCulture) is >= 1 and <= 12 and var monthNumber)
        {
            FuzzAssert.False(dateTime.HasValue || dateOnly.HasValue, $"The month {FuzzAssert.Format(text)} is read as a date");
            var firstInstant = new DateTime(year, monthNumber, 1, 0, 0, 0, DateTimeKind.Utc);
            var lastInstant = new DateTime(year, monthNumber, DateTime.DaysInMonth(year, monthNumber), 0, 0, 0, DateTimeKind.Utc).AddTicks(TimeSpan.TicksPerDay - 1);
            CheckRange(dateTimeRange, instant => instant);
            CheckRange(dateTimeOffsetRange, instant => new DateTimeOffset(instant));
            CheckRange(dateOnlyRange, DateOnly.FromDateTime);

            void CheckRange<T>(RangeSyntax<T>? range, Func<DateTime, T> convert)
            {
                FuzzAssert.True(range is not null && range.IsInRange(convert(firstInstant)) && range.IsInRange(convert(lastInstant)), $"The range of {FuzzAssert.Format(text)} as a {typeof(T).Name} is not the whole month");
                FuzzAssert.False(firstInstant > DateTime.MinValue && range.IsInRange(convert(firstInstant.AddTicks(-1))), $"The range of {FuzzAssert.Format(text)} as a {typeof(T).Name} starts before the month");
                FuzzAssert.False(lastInstant < DateTime.MaxValue && range.IsInRange(convert(lastInstant.AddTicks(1))), $"The range of {FuzzAssert.Format(text)} as a {typeof(T).Name} ends after the month");
            }
        }
    }

    // The offset of the value can move it to the previous or next day in UTC
    private static void CheckDateIsInText(string text, DateTime value)
    {
        var numbers = new HashSet<int>();
        foreach (Match match in NumberRegex().Matches(text))
        {
            if (int.TryParse(match.ValueSpan, NumberStyles.None, CultureInfo.InvariantCulture, out var number))
            {
                numbers.Add(number);
            }
        }

        for (var days = -1; days <= 1; days++)
        {
            var dayNumber = DateOnly.FromDateTime(value).DayNumber + days;
            if (dayNumber < DateOnly.MinValue.DayNumber || dayNumber > DateOnly.MaxValue.DayNumber)
                continue;

            var date = DateOnly.FromDayNumber(dayNumber);
            if (numbers.Contains(date.Day) && (numbers.Contains(date.Year) || numbers.Contains(date.Year % 100)))
                return;
        }

        FuzzAssert.Fail($"The date {value:O} is not in the text {FuzzAssert.Format(text)}");
    }

    private static readonly string[] DateTokens =
    [
        "2026", "26", "03", "3", "18", "1", "12", "31", "10", "30", "-", "/", ".", ":", " ", ",", "T", "Z", "+", "+02:00", "-0800", "AM", "PM", "GMT",
        "Jan", "January", "Mar", "March", "Dec", "Wed", "Wednesday", "Sunday", "Fri", "A.D.", "9999-12", "0001-01", "10:30:15.123", "10:30, ", "AM 10:30", "年", "月", "日", "時", "分", "秒", "년", "월", "일",
    ];

    private static IEnumerable<(string Name, byte[] Data)> GetDateSeeds()
    {
        string[] texts =
        [
            "2026-03-18", "2026-3-8", "2026/03/18", "03/18/2026", "3.18.2026", "18 Mar 26", "March 18, 2026", "Wed, 18 Mar 2026 10:30:00 GMT", "3/18/2026 A.D.",
            "2026-03-18T10:30", "2026-03-18T10:30:15.123Z", "2026-03-18T23:30-08:00", "2026-03-18 +02:00", "3/18/2026 10 AM", "10:00 3/18/2026", "2026-01-05-08",
            "2026-01", "2026-1", " 2026-12 ", "0001-01", "9999-12", "2026-13", "01/2026", "Jan 2026", "2026-01 10:00", "2026-01 1 AM", "2026-01 +08",
            "2026-01 -08:00", "2026-01 10:00 -0800", "1/2", "1.5", "Mar 18", "3/18 10 AM", "10:00", "10:30:15.123", "10 AM", "Wed 10:00", "9999-12-31", "0001-01-01",
            "10:30 AM, 3/18/2026", "10:30:15.5, 3/18/2026", "10:30:15.5, 3/18", "10:30 Wed, 18 Mar 2026", "2026-03-18 AM 10:30", "3/18 AM 10:30",
            "2026年3月18日 10時30分15秒", "2026年3月18", "2026년 3월 18일 PM 10:30", "3月18日 10時30分", "10时30分 3月18日", "3/18 10時", "3月18 10",
            "18 Wed Mar 2026", "Mar Wed 18 2026", "18 Mar Wednesday 2026 10:30", "18 Wed Mar", "Wed 18", "Sun Mar 2026", "2019-3 Fri -3",
        ];

        var index = 0;
        foreach (var text in texts)
        {
            yield return FuzzSeed.FromText(string.Create(CultureInfo.InvariantCulture, $"{index:D3}-{text}"), text);
            index++;
        }
    }

    private static StringMatchMode GetMatchMode(byte options) => (StringMatchMode)((options & MatchModeOptions) >> MatchModeShift);

    private static bool MatchesString(string? text, string value, StringMatchMode matchMode, StringComparison comparisonType)
    {
        return text is not null && matchMode switch
        {
            StringMatchMode.Exact => string.Equals(text, value, comparisonType),
            StringMatchMode.StartsWith => text.StartsWith(value, comparisonType),
            StringMatchMode.EndsWith => text.EndsWith(value, comparisonType),
            _ => text.Contains(value, comparisonType),
        };
    }

    private static QueryBuilder<QueryItem> CreateQueryBuilder(byte options)
    {
        var builder = new QueryBuilder<QueryItem>(new FixedTimeProvider(Now));
        builder.AddHandler<string>("name", (item, value) => item.Name is not null && item.Name.Contains(value, StringComparison.Ordinal));
        builder.AddRangeHandler<int>("age", (item, range) => range.IsInRange(item.Age));
        builder.AddRangeHandler<int?>("rank", (item, range) => range.IsInRange(item.Rank));
        builder.AddRangeHandler<DateTime>("created", (item, range) => range.IsInRange(item.Created));
        builder.AddRangeHandler<DateOnly>("day", (item, range) => range.IsInRange(item.Day));
        builder.AddRangeHandler<double>("score", (item, range) => range.IsInRange(item.Score));

        // The decimal floating-point type of .NET 11 (decimal on .NET 10), compared with the score
#if NET11_0_OR_GREATER
        builder.AddRangeHandler<System.Numerics.Decimal64>("price", (item, range) => range.IsInRange((System.Numerics.Decimal64)item.Score));
#else
        builder.AddRangeHandler<decimal>("price", (item, range) => double.IsFinite(item.Score) && Math.Abs(item.Score) < 1e28 && range.IsInRange((decimal)item.Score));
#endif
        builder.AddHandler<bool>("open", (item, value) => item.IsOpen == value);
        builder.AddHandler<QueryItemStatus>("status", (item, op, value) => op switch
        {
            KeyValueOperator.EqualTo => item.Status == value,
            KeyValueOperator.NotEqualTo => item.Status != value,
            _ => item.Status.CompareTo(value) < 0,
        });
        builder.AddHandler("is", "open", item => item.IsOpen);
        builder.AddHandler("is", "closed", item => !item.IsOpen);
        builder.AddHandler("tag", (QueryItem item, KeyValueOperator op, string value) => op is KeyValueOperator.NotEqualTo ? !item.Tags.Contains(value) : item.Tags.Contains(value));
        if ((options & FreeTextOption) != 0)
        {
            builder.SetTextFilterHandler(MatchesText);
        }

        if ((options & UnhandledPropertyOption) != 0)
        {
            builder.SetUnhandledPropertyHandler(MatchesProperty);
        }

        return builder;
    }

    private static ExpressionQueryBuilder<QueryItem> CreateExpressionQueryBuilder(byte options)
    {
        var builder = new ExpressionQueryBuilder<QueryItem>(new FixedTimeProvider(Now));
        builder.AddHandler("name", item => item.Name, GetMatchMode(options), (options & IgnoreCaseOption) != 0 ? StringComparison.OrdinalIgnoreCase : null);
        builder.AddHandler<int>("age", item => item.Age);
        builder.AddHandler<int?>("rank", item => item.Rank);
        builder.AddHandler<DateTime>("created", item => item.Created);
        builder.AddHandler<DateOnly>("day", item => item.Day);
        builder.AddHandler<double>("score", item => item.Score);
        builder.AddHandler<bool>("open", item => item.IsOpen);
        builder.AddHandler<QueryItemStatus>("status", item => item.Status);
        builder.AddHandler("tag", KeyValueOperator.EqualTo, value => item => item.Tags.Contains(value));
        builder.AddHandler("tag", KeyValueOperator.LessThan, value => item => item.Tags.Count < value.Length);
        if ((options & FreeTextOption) != 0)
        {
            builder.SetFreeTextHandler(text => item => MatchesText(item, text));
        }

        if ((options & UnhandledPropertyOption) != 0)
        {
            // Returning null for some properties falls back to free text
            builder.SetUnhandledPropertyHandler((name, op, value) => Hash(name) % 3 == 0 ? null : item => MatchesProperty(item, name, op, value));
        }

        return builder;
    }

    private static bool MatchesText(QueryItem item, string text)
    {
        return (item.Name is not null && text.Length > 0 && item.Name.Contains(text, StringComparison.Ordinal)) || (unchecked(Hash(text) + (uint)item.Id) % 3 == 0);
    }

    private static bool MatchesProperty(QueryItem item, string name, KeyValueOperator op, string value)
    {
        return unchecked(Hash(name + (char)op + value) + (uint)item.Id) % 2 == 0;
    }

    /// <summary>
    /// Evaluates the query as the combination of its terms that its syntax tree describes, each term evaluated by
    /// <paramref name="createTerm"/>. Returns <see langword="null"/> when the query has too many terms.
    /// </summary>
    private static Func<QueryItem, bool>? CreateOracle(string text, Func<Term, Func<QueryItem, bool>> createTerm)
    {
        if (string.IsNullOrWhiteSpace(text))
            return _ => true;

        var syntax = QuerySyntax.Parse(text);
        var terms = GetTerms(syntax);
        if (terms.Count > MaxTerms || !terms.All(IsStandalone))
            return null;

        var predicates = new Dictionary<Term, Func<QueryItem, bool>>();
        foreach (var term in terms)
        {
            predicates.Add(term, createTerm(term));
        }

        return item => Evaluate(syntax, term => predicates[term](item));
    }

    // Walks the tree with an explicit stack: a long conjunction is a left-leaning tree as deep as its term count
    private static bool Evaluate(QuerySyntax root, Func<Term, bool> evaluateTerm)
    {
        var stack = new Stack<(QuerySyntax Node, bool Visited)>();
        var values = new Stack<bool>();
        stack.Push((root, false));
        while (stack.TryPop(out var item))
        {
            switch (item.Node)
            {
                case TextQuerySyntax node:
                    values.Push(evaluateTerm(GetTerm(node)));
                    break;

                case KeyValueQuerySyntax node:
                    values.Push(evaluateTerm(GetTerm(node)));
                    break;

                case ParenthesizedQuerySyntax node:
                    stack.Push((node.Query, false));
                    break;

                case NegatedQuerySyntax node when !item.Visited:
                    stack.Push((node, true));
                    stack.Push((node.Query, false));
                    break;

                case NegatedQuerySyntax:
                    values.Push(!values.Pop());
                    break;

                case AndQuerySyntax node when !item.Visited:
                    stack.Push((node, true));
                    stack.Push((node.Right, false));
                    stack.Push((node.Left, false));
                    break;

                case OrQuerySyntax node when !item.Visited:
                    stack.Push((node, true));
                    stack.Push((node.Right, false));
                    stack.Push((node.Left, false));
                    break;

                case AndQuerySyntax:
                {
                    var right = values.Pop();
                    var left = values.Pop();
                    values.Push(left && right);
                    break;
                }

                case OrQuerySyntax:
                {
                    var right = values.Pop();
                    var left = values.Pop();
                    values.Push(left || right);
                    break;
                }

                default:
                    throw new FuzzAssertionException($"Unexpected node {item.Node.Kind}");
            }
        }

        FuzzAssert.Equal(1, values.Count, "The syntax tree does not evaluate to a single value");
        return values.Pop();
    }

    /// <summary>Checks the tokens and nodes of the tree, and returns the distinct terms of the query.</summary>
    private static HashSet<Term> CheckSyntaxTree(QuerySyntax root, string text)
    {
        var terms = new HashSet<Term>();
        var previousEnd = 0;
        var stack = new Stack<QueryNodeOrToken>();
        stack.Push(root);
        while (stack.TryPop(out var current))
        {
            var span = current.Span;
            FuzzAssert.True(span.Start >= 0 && span.Start <= span.End && span.End <= text.Length, $"The span {span} of a {current.Kind} is outside the query of length {text.Length}");

            if (current is QueryToken token)
            {
                CheckToken(token, text, ref previousEnd);
                continue;
            }

            var node = (QuerySyntax)current;
            var children = node.GetChildren();
            FuzzAssert.True(children.Length > 0, $"The {node.Kind} has no child");
            FuzzAssert.Equal(children[0].Span.Start, span.Start, $"The span of a {node.Kind} does not start at its first child");
            FuzzAssert.Equal(children[^1].Span.End, span.End, $"The span of a {node.Kind} does not end at its last child");
            CheckNode(node, text, terms);
            for (var i = children.Length - 1; i >= 0; i--)
            {
                stack.Push(children[i]);
            }
        }

        FuzzAssert.True(text.AsSpan(previousEnd).IsWhiteSpace(), $"The tokens do not cover the end of the query from {previousEnd}");
        return terms;
    }

    private static void CheckNode(QuerySyntax node, string text, HashSet<Term> terms)
    {
        switch (node)
        {
            case TextQuerySyntax textQuery:
                FuzzAssert.True(textQuery.TextToken.Kind is QuerySyntaxKind.TextToken or QuerySyntaxKind.QuotedTextToken, $"The text of a query is a {textQuery.TextToken.Kind}");
                FuzzAssert.True(textQuery.TextToken.Span.Length > 0 || text.AsSpan().IsWhiteSpace(), "A text query is empty");
                terms.Add(GetTerm(textQuery));
                break;

            case KeyValueQuerySyntax keyValue:
                FuzzAssert.Equal(QuerySyntaxKind.TextToken, keyValue.KeyToken.Kind, "The key of a key-value query is not text");
                FuzzAssert.True(keyValue.KeyToken.Span.Length > 0, "The key of a key-value query is empty");
                FuzzAssert.Equal(keyValue.KeyToken.Span.End, keyValue.OperatorToken.Span.Start, "The operator of a key-value query does not follow its key");
                FuzzAssert.Equal(keyValue.OperatorToken.Span.End, keyValue.ValueToken.Span.Start, "The value of a key-value query does not follow its operator");
                FuzzAssert.True(keyValue.ValueToken.Kind is QuerySyntaxKind.TextToken or QuerySyntaxKind.QuotedTextToken, $"The value of a key-value query is a {keyValue.ValueToken.Kind}");
                terms.Add(GetTerm(keyValue));
                break;

            case AndQuerySyntax andQuery:
                FuzzAssert.Equal(andQuery.Operator is null, andQuery.IsImplicit, "IsImplicit disagrees with Operator");
                FuzzAssert.True(andQuery.Operator is null or { Kind: QuerySyntaxKind.AndKeyword }, "The operator of an AND query is not AND");
                break;

            case OrQuerySyntax orQuery:
                FuzzAssert.Equal(QuerySyntaxKind.OrKeyword, orQuery.OperatorToken.Kind, "The operator of an OR query is not OR");
                break;

            case NegatedQuerySyntax negatedQuery:
                FuzzAssert.Equal(QuerySyntaxKind.NotKeyword, negatedQuery.OperatorToken.Kind, "The operator of a NOT query is not NOT");
                break;

            case ParenthesizedQuerySyntax parenthesizedQuery:
                FuzzAssert.Equal(QuerySyntaxKind.OpenParenthesisToken, parenthesizedQuery.OpenParenthesisToken.Kind, "A parenthesized query does not start with '('");
                FuzzAssert.Equal(QuerySyntaxKind.CloseParenthesisToken, parenthesizedQuery.CloseParenthesisToken.Kind, "A parenthesized query does not end with ')'");
                break;

            default:
                FuzzAssert.Fail($"Unexpected node {node.Kind}");
                break;
        }
    }

    private static void CheckToken(QueryToken token, string text, ref int previousEnd)
    {
        var span = token.Span;
        FuzzAssert.True(ReferenceEquals(text, token.QueryText), "The token does not hold the query text");
        FuzzAssert.True(span.Start >= previousEnd, $"The token {span} overlaps or precedes the previous token, which ends at {previousEnd}");
        FuzzAssert.True(text.AsSpan(previousEnd, span.Start - previousEnd).IsWhiteSpace(), $"The text between {previousEnd} and the token {span} is not whitespace");
        previousEnd = span.End;

        var tokenText = token.Text;
        FuzzAssert.Equal(text.Substring(span.Start, span.Length), tokenText, "The text of a token is not the text of its span");

        // A missing token (the closing parenthesis of "(a", the empty value of "key:") is empty
        if (span.Length == 0)
        {
            FuzzAssert.True(token.Value is null or "", "An empty token has a value");
            FuzzAssert.True(token.Kind is QuerySyntaxKind.TextToken || span.Start == text.Length, $"An empty {token.Kind} is not at the end of the query");
            return;
        }

        switch (token.Kind)
        {
            case QuerySyntaxKind.TextToken:
                FuzzAssert.Equal(tokenText, token.Value, $"The value of a {token.Kind} is not its text");
                break;

            case QuerySyntaxKind.QuotedTextToken:
                FuzzAssert.True(token.Value is not null, "A quoted text has no value");
                var escaped = "\"" + token.Value.Replace("\"", "\"\"", StringComparison.Ordinal);
                if (tokenText != escaped + "\"")
                {
                    FuzzAssert.Equal(escaped, tokenText, "The value of a quoted text is not its unescaped text");
                    FuzzAssert.Equal(text.Length, span.End, "A quoted text without its closing quote does not end the query");
                }

                break;

            default:
                var expected = token.Kind switch
                {
                    QuerySyntaxKind.OpenParenthesisToken => "(",
                    QuerySyntaxKind.CloseParenthesisToken => ")",
                    QuerySyntaxKind.ColonToken => ":",
                    QuerySyntaxKind.EqualOperatorToken => "=",
                    QuerySyntaxKind.NotEqualOperatorToken => "<>",
                    QuerySyntaxKind.LessThanOperatorToken => "<",
                    QuerySyntaxKind.LessThanOrEqualOperatorToken => "<=",
                    QuerySyntaxKind.GreaterThanOperatorToken => ">",
                    QuerySyntaxKind.GreaterThanOrEqualOperatorToken => ">=",
                    QuerySyntaxKind.AndKeyword => "and",
                    QuerySyntaxKind.OrKeyword => "or",
                    QuerySyntaxKind.NotKeyword => tokenText is "-" ? "-" : "not",
                    _ => throw new FuzzAssertionException($"Unexpected token {token.Kind}"),
                };

                FuzzAssert.True(string.Equals(expected, tokenText, StringComparison.OrdinalIgnoreCase), $"The text {FuzzAssert.Format(tokenText)} of a {token.Kind} is not {FuzzAssert.Format(expected)}");
                break;
        }
    }

    private static HashSet<Term> GetTerms(QuerySyntax root)
    {
        var terms = new HashSet<Term>();
        var stack = new Stack<QuerySyntax>();
        stack.Push(root);
        while (stack.TryPop(out var node))
        {
            switch (node)
            {
                case TextQuerySyntax textQuery:
                    terms.Add(GetTerm(textQuery));
                    break;

                case KeyValueQuerySyntax keyValue:
                    terms.Add(GetTerm(keyValue));
                    break;

                default:
                    foreach (var child in node.GetChildren())
                    {
                        if (child is QuerySyntax childNode)
                        {
                            stack.Push(childNode);
                        }
                    }

                    break;
            }
        }

        return terms;
    }

    private static Term GetTerm(TextQuerySyntax node)
    {
        FuzzAssert.True(node.TextToken.Value is not null, "A text query has no value");
        return new Term(Key: null, KeyValueOperator.EqualTo, node.TextToken.Value);
    }

    private static Term GetTerm(KeyValueQuerySyntax node)
    {
        FuzzAssert.True(node.KeyToken.Value is not null && node.ValueToken.Value is not null, "A key-value query has no key or no value");
        var op = node.OperatorToken.Kind switch
        {
            QuerySyntaxKind.ColonToken or QuerySyntaxKind.EqualOperatorToken => KeyValueOperator.EqualTo,
            QuerySyntaxKind.NotEqualOperatorToken => KeyValueOperator.NotEqualTo,
            QuerySyntaxKind.LessThanOperatorToken => KeyValueOperator.LessThan,
            QuerySyntaxKind.LessThanOrEqualOperatorToken => KeyValueOperator.LessThanOrEqual,
            QuerySyntaxKind.GreaterThanOperatorToken => KeyValueOperator.GreaterThan,
            QuerySyntaxKind.GreaterThanOrEqualOperatorToken => KeyValueOperator.GreaterThanOrEqual,
            _ => throw new FuzzAssertionException($"The operator of a key-value query is a {node.OperatorToken.Kind}"),
        };

        return new Term(node.KeyToken.Value, op, node.ValueToken.Value);
    }

    // Whether the query made of the term alone is that term
    private static bool IsStandalone(Term term)
    {
        return ParseQuery(GetTermText(term)) switch
        {
            TextQuerySyntax textQuery => GetTerm(textQuery) == term,
            KeyValueQuerySyntax keyValueQuery => GetTerm(keyValueQuery) == term,
            _ => false,
        };
    }

    /// <summary>
    /// Gets whether a key is a parenthesis or an operator. The parser reads it as text, and so as a key, only after another
    /// term: "a ):b" and "a ::b" hold the key-value queries "):b" and "::b", but alone, "):b" and "::b" are text queries.
    /// </summary>
    private static bool IsContextDependentKey(string? key) => key is ")" or ":" or "=" or "<" or ">" or "<=" or ">=" or "<>";

    // The query made of the term alone, with the value quoted
    private static string GetTermText(Term term)
    {
        var value = "\"" + term.Value.Replace("\"", "\"\"", StringComparison.Ordinal) + "\"";
        if (term.Key is null)
            return value;

        var op = term.Operator switch
        {
            KeyValueOperator.EqualTo => ":",
            KeyValueOperator.NotEqualTo => "<>",
            KeyValueOperator.LessThan => "<",
            KeyValueOperator.LessThanOrEqual => "<=",
            KeyValueOperator.GreaterThan => ">",
            KeyValueOperator.GreaterThanOrEqual => ">=",
            _ => throw new FuzzAssertionException($"Unexpected operator {term.Operator}"),
        };

        return term.Key + op + value;
    }

    private static QuerySyntax? ParseQuery(string text)
    {
        try
        {
            return QuerySyntax.Parse(text);
        }
        catch (QueryTooComplexException)
        {
            return null;
        }
    }

    private static bool IsTrue(Term term, int assignment)
    {
        return unchecked((Hash(term.Key ?? "\0") * 31) + (Hash(term.Value) * 7) + (uint)term.Operator + (uint)assignment) % 5 < 2 ^ (assignment % 2 == 0);
    }

    // FNV-1a: string.GetHashCode is randomized per process, and a failure must replay
    private static uint Hash(string value)
    {
        var hash = 2166136261u;
        foreach (var c in value)
        {
            hash = unchecked((hash ^ c) * 16777619u);
        }

        return hash;
    }

    private static IEnumerable<(string Name, byte[] Data)> GetSeeds(byte optionsMask)
    {
        var index = 0;
        foreach (var text in GetTestStrings())
        {
            var options = (byte)(index & optionsMask);
            yield return FuzzSeed.FromText(string.Create(CultureInfo.InvariantCulture, $"{index:D3}-{text}"), [options], text);
            index++;
        }
    }

    // The string literals of the unit tests: queries, values, and a few other strings
    private static IEnumerable<string> GetTestStrings()
    {
        string[] queries =
        [
            "name:john AND age>=21", "(name:\"john doe\" OR name:jane) AND age>21", "name<>john", "-name:john", "NOT name:john", "created:\"this week\"", "created:this_week",
            "age:13..19", "stars:10..*", "created:*..2024-12-31", "created>@today-1w", "created:@today-2w..@today", "is_open:true free form text",
            "is_open:true AND NOT \"free form text\"", "status:Active OR (rank<=0 -tag:bug) day>=2026-01-01 score:1.5..*", "is:open tag<abc other:value \"a \"\" b\"",
            "status<Closed", "status>=pending", "status:Active..Closed", "status<>Closed..*", "-status>1", "previous<=Closed OR previous:*..Active", "previous<>pending",
            "status:42 OR status<-1", "name:John", "name:john -name:doe", "name<>JOHN", "name:\"\"", "name<John",
            "price:1,000.5", "price>=1.5e1", "price:0.1..2.5", "price:NaN", "price<-Infinity",
            "created:2026-03-15", "created<>2026-03-15", "created<=2026-03-15", "created>2026-03-15", "created:2026-03-01..2026-03-15", "created:2026-03-15T00:00",
            "created:9999-12-31", "created>9999-12-31", "created<=9999-12-31",
            "created:2026-03", "created<>2026-03", "created>2026-02", "created:2026-01..2026-03", "created:1/2", "created:10:00", "created<>1.5",
            "age<>abc", "status<>unknown", "size<5 OR size>=1", "size:1..5", "total<5 total>-1", "total:*..5", "rank<5", "rank<>1..5", "score<5 OR score>=NaN", "size<>abc", "name>john",
            "release<2.0", "release>=1.0", "release:*..2.0", "release<>1.0..2.0", "release<>1.0", "-release<=2.0.1",
            "address:10.0.0.1", "address<>10.0.0.1", "-address:\"::1\"", "address<10.0.0.1", "address<>abc", "code:1", "code<>1", "code=-1 OR code:0", "code>=1",
            "name:john and:x", "or:x OR and:y", "-and<>1 (or:\"a b\")", "a and :x", "a AND or>=", "state:and:x",
            "(name:john OR name:doe) (age>1 OR rank<5) (status:active OR created:today)", "a -(b OR c d) (e OR f (g OR h))",
        ];

        var result = new HashSet<string>(StringComparer.Ordinal);
        foreach (var query in queries)
        {
            if (result.Add(query))
                yield return query;
        }

        foreach (var name in (string[])["QueryBuilderTests.cs", "ExpressionQueryBuilderTests.cs", "ValueParserTests.cs"])
        {
            var source = FuzzResources.ReadText(typeof(SimpleQueryLanguageFuzzTargets).Assembly, name);
            foreach (Match match in StringLiteralRegex().Matches(source))
            {
                var value = Unescape(match.Groups["value"].Value);
                if (value.Length > 0 && result.Add(value))
                    yield return value;
            }
        }
    }

    private static string Unescape(string value)
    {
        var result = new StringBuilder(value.Length);
        for (var i = 0; i < value.Length; i++)
        {
            if (value[i] != '\\' || i + 1 >= value.Length)
            {
                result.Append(value[i]);
                continue;
            }

            i++;
            switch (value[i])
            {
                case 'n':
                    result.Append('\n');
                    break;
                case 'r':
                    result.Append('\r');
                    break;
                case 't':
                    result.Append('\t');
                    break;
                case '0':
                    result.Append('\0');
                    break;
                case 'u' when i + 4 < value.Length:
                    result.Append((char)int.Parse(value.AsSpan(i + 1, 4), NumberStyles.HexNumber, CultureInfo.InvariantCulture));
                    i += 4;
                    break;
                default:
                    result.Append(value[i]);
                    break;
            }
        }

        return result.ToString();
    }

    [GeneratedRegex(@"(?<![@$])""(?<value>(?:[^""\\\r\n]|\\.)*)""", RegexOptions.ExplicitCapture, matchTimeoutMilliseconds: 10_000)]
    private static partial Regex StringLiteralRegex();

    [GeneratedRegex(@"\A *(?<year>[0-9]{4})-(?<month>[0-9]{1,2}) *\z", RegexOptions.ExplicitCapture, matchTimeoutMilliseconds: 10_000)]
    private static partial Regex MonthRegex();

    [GeneratedRegex("(and|or)(?=[:=<>])", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.ExplicitCapture, matchTimeoutMilliseconds: 10_000)]
    private static partial Regex KeywordBeforeOperatorRegex();

    [GeneratedRegex("[0-9]+", RegexOptions.None, matchTimeoutMilliseconds: 10_000)]
    private static partial Regex NumberRegex();

    /// <summary>A term of a query: free text when <see cref="Key"/> is <see langword="null"/>, otherwise a key-value query.</summary>
    private readonly record struct Term(string? Key, KeyValueOperator Operator, string Value);

    private sealed class FixedTimeProvider(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }

    private enum QueryItemStatus
    {
        Active,
        Closed,
        Pending,
    }

    /// <summary>A value without an equality operator.</summary>
    private readonly struct QueryItemCode(int value) : IEquatable<QueryItemCode>
    {
        private readonly int _value = value;

        public bool Equals(QueryItemCode other) => _value == other._value;
        public override bool Equals([NotNullWhen(true)] object? obj) => obj is QueryItemCode other && Equals(other);
        public override int GetHashCode() => _value;

        public static bool TryParse(string value, IFormatProvider? provider, out QueryItemCode result)
        {
            var parsed = int.TryParse(value, provider, out var number);
            result = new QueryItemCode(number);
            return parsed;
        }
    }

    private sealed record QueryItem(int Id, string? Name, int Age, int? Rank, DateTime Created, DateOnly Day, double Score, bool IsOpen, QueryItemStatus Status, IReadOnlyList<string> Tags)
    {
        public QueryItemStatus? Previous { get; init; }
        public Version? Release { get; init; }
        public IPAddress? Address { get; init; }
        public QueryItemCode? Code { get; init; }
    }
}
