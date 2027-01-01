using System.Collections.Frozen;
using System.Globalization;
using System.Runtime.InteropServices;

namespace Meziantou.Framework.Geo.Internals;

/// <summary>
/// Estimates the size of the query that SQLite prepares to read a view. SQLite merges the views and the subqueries in the query
/// that reads them, with a copy of the expression of a column for each of its uses: when each view of a chain uses twice the
/// column of the previous one, the size doubles at each view. It has no limit for this work, and does not call the progress
/// handler during it.
/// </summary>
/// <remarks>
/// The estimate is an upper bound: a query uses the expressions of its sources at most as many times as the name that it uses the
/// most. The names are not resolved: the columns of two tables that have the same name are counted together.
/// </remarks>
/// <param name="views">The statements of the views, by name. The largest one is used when several ones have the same name.</param>
/// <param name="virtualTables">The names of the virtual tables that can read a view.</param>
internal sealed class GeoPackageViewAnalyzer(IReadOnlyDictionary<string, List<string>> views, IReadOnlySet<string> virtualTables)
{
    /// <summary>The largest estimate, in tokens of SQL. SQLite prepares a query of this size in less than a second, with less than 300 MB.</summary>
    public const int MaxSize = 1_000_000;

    /// <summary>The largest number of nested queries in a view, and of views and queries that read each other.</summary>
    private const int MaxDepth = 100;

    /// <summary>The list of the tables, as a table or a function: SQLite prepares a query on each view to return it.</summary>
    private const string TableList = "pragma_table_list";

    // The words that can be before an operand: the name after another word is an alias
    private static readonly FrozenSet<string> Keywords = FrozenSet.Create(
        StringComparer.OrdinalIgnoreCase,
        "ABORT", "ACTION", "ADD", "AFTER", "ALL", "ALTER", "ALWAYS", "ANALYZE", "AND", "AS", "ASC", "ATTACH", "AUTOINCREMENT", "BEFORE", "BEGIN", "BETWEEN", "BY", "CASCADE", "CASE",
        "CAST", "CHECK", "COLLATE", "COLUMN", "COMMIT", "CONFLICT", "CONSTRAINT", "CREATE", "CROSS", "CURRENT", "CURRENT_DATE", "CURRENT_TIME", "CURRENT_TIMESTAMP", "DATABASE", "DEFAULT",
        "DEFERRABLE", "DEFERRED", "DELETE", "DESC", "DETACH", "DISTINCT", "DO", "DROP", "EACH", "ELSE", "END", "ESCAPE", "EXCEPT", "EXCLUDE", "EXCLUSIVE", "EXISTS", "EXPLAIN", "FAIL",
        "FILTER", "FIRST", "FOLLOWING", "FOR", "FOREIGN", "FROM", "FULL", "GENERATED", "GLOB", "GROUP", "GROUPS", "HAVING", "IF", "IGNORE", "IMMEDIATE", "IN", "INDEX", "INDEXED",
        "INITIALLY", "INNER", "INSERT", "INSTEAD", "INTERSECT", "INTO", "IS", "ISNULL", "JOIN", "KEY", "LAST", "LEFT", "LIKE", "LIMIT", "MATCH", "MATERIALIZED", "NATURAL", "NO", "NOT",
        "NOTHING", "NOTNULL", "NULL", "NULLS", "OF", "OFFSET", "ON", "OR", "ORDER", "OTHERS", "OUTER", "OVER", "PARTITION", "PLAN", "PRAGMA", "PRECEDING", "PRIMARY", "QUERY", "RAISE",
        "RANGE", "RECURSIVE", "REFERENCES", "REGEXP", "REINDEX", "RELEASE", "RENAME", "REPLACE", "RESTRICT", "RETURNING", "RIGHT", "ROLLBACK", "ROW", "ROWS", "SAVEPOINT", "SELECT", "SET",
        "TABLE", "TEMP", "TEMPORARY", "THEN", "TIES", "TO", "TRANSACTION", "TRIGGER", "UNBOUNDED", "UNION", "UNIQUE", "UPDATE", "USING", "VACUUM", "VALUES", "VIEW", "VIRTUAL", "WHEN",
        "WHERE", "WINDOW", "WITH", "WITHIN", "WITHOUT");

    private readonly Dictionary<string, List<Query>> _views = new(SqliteNameComparer.Instance);

    /// <summary>A value indicating whether a view reads a table that runs its own queries on views, which are not known.</summary>
    private bool _readsAnyView;

    /// <summary>Checks the size of the query that reads a view, and of the ones that the virtual tables it reads can run.</summary>
    /// <exception cref="FormatException">The estimate is larger than <see cref="MaxSize"/>.</exception>
    public void Check(string view)
    {
        _ = MeasureView(view, depth: 0);
        if (_readsAnyView)
        {
            CheckAll();
        }
    }

    /// <summary>Checks the size of the queries that read each view.</summary>
    /// <exception cref="FormatException">An estimate is larger than <see cref="MaxSize"/>.</exception>
    public void CheckAll()
    {
        foreach (var view in views.Keys)
        {
            _ = MeasureView(view, depth: 0);
        }
    }

    /// <summary>Gets a value indicating whether a statement creates a virtual table.</summary>
    /// <param name="sql">The statement in <c>sqlite_master</c>: <c>CREATE VIRTUAL TABLE name USING module(...)</c>, where SQLite removed the name of the schema and <c>IF NOT EXISTS</c>.</param>
    /// <param name="module">The name of the module, or <see langword="null"/> when the statement does not have this form.</param>
    public static bool IsVirtualTable(string sql, out string? module)
    {
        var tokens = Parser.Tokenize(sql);
        module = tokens.Count > 5 && tokens[4].IsKeyword("USING") && tokens[5].IsTableName ? tokens[5].Text : null;
        return tokens[1].IsKeyword("VIRTUAL");
    }

    private Size MeasureView(string name, int depth)
    {
        if (!_views.TryGetValue(name, out var queries))
        {
            queries = views[name].ConvertAll(sql => new Parser(sql, name).Parse());
            _views.Add(name, queries);
        }

        return Measure(queries, name, depth);
    }

    private Size Measure(List<Query> queries, string view, int depth)
    {
        var result = new Size(1, 1);
        foreach (var query in queries)
        {
            var size = Measure(query, view, depth);
            result = new Size(Math.Max(result.Total, size.Total), Math.Max(result.Parts, size.Parts));
        }

        return result;
    }

    private Size Measure(Query query, string view, int depth)
    {
        if (query.Size is { } known)
            return known;

        if (depth > MaxDepth)
            throw new FormatException($"The view '{view}' has too many nested queries.");

        // A query that reads itself is recursive, or not valid: SQLite does not merge it
        query.Size = new Size(1, 1);
        var total = 0d;
        var parts = 0d;
        foreach (var part in query.Parts)
        {
            // SQLite also copies the query for each part of the UNION ALL that it reads
            var sources = 0d;
            var copies = 1d;
            foreach (var source in part.Sources)
            {
                var size = source.Query is null ? MeasureTable(source.Name, query, view, depth) : Measure(source.Query, view, depth + 1);
                sources = (sources * size.Parts) + (size.Total * copies);
                copies *= size.Parts;
            }

            var expressions = 0d;
            foreach (var source in part.ExpressionSources)
            {
                expressions += (source.Query is null ? MeasureTable(source.Name, query, view, depth) : Measure(source.Query, view, depth + 1)).Total;
            }

            total += ((part.TokenCount + expressions) * part.MaxResultUses * copies) + (part.MaxUses * sources);
            parts += copies;
        }

        // The products are not finite when the numbers are too large
        if (!(total <= MaxSize))
            throw new FormatException($"The view '{view}' uses the columns of other views or subqueries too many times.");

        var result = new Size(total, parts);
        query.Size = result;
        return result;

        Size MeasureTable(string? name, Query reader, string readerView, int readerDepth)
        {
            var size = new Size(1, 1);
            if (name is null)
                return size;

            // A name is the one of a common table expression, or of a view: the scopes are not checked, and the largest one is used
            if (reader.CommonTables.TryGetValue(name, out var commonTables))
            {
                size = Measure(commonTables, readerView, readerDepth + 1);
            }

            _readsAnyView |= virtualTables.Contains(name) || name.Equals(TableList, StringComparison.OrdinalIgnoreCase);
            return views.ContainsKey(name) ? Max(size, MeasureView(name, readerDepth + 1)) : size;
        }

        static Size Max(Size a, Size b) => new(Math.Max(a.Total, b.Total), Math.Max(a.Parts, b.Parts));
    }

    /// <param name="Total">The number of tokens of the query, with its sources merged.</param>
    /// <param name="Parts">The number of parts of a compound query, such as the ones of a <c>UNION ALL</c>.</param>
    [StructLayout(LayoutKind.Auto)]
    private readonly record struct Size(double Total, double Parts);

    /// <summary>A <c>SELECT</c>, with the parts of a compound one.</summary>
    /// <param name="commonTables">The common table expressions of the whole view.</param>
    private sealed class Query(Dictionary<string, List<Query>> commonTables)
    {
        public Dictionary<string, List<Query>> CommonTables { get; } = commonTables;

        public List<QueryPart> Parts { get; } = [];

        public Size? Size { get; set; }
    }

    /// <summary>A table by its name (<see langword="null"/> for a function that reads no view), or a subquery.</summary>
    [StructLayout(LayoutKind.Auto)]
    private readonly record struct Source(string? Name, Query? Query);

    private sealed class QueryPart
    {
        private readonly HashSet<string> _aliases = new(SqliteNameComparer.Instance);
        private readonly Dictionary<string, double> _usesAfterResult = new(SqliteNameComparer.Instance);
        private readonly Dictionary<string, double> _escapedUses = new(SqliteNameComparer.Instance);

        /// <summary>The number of uses of each name, without the ones in the subqueries of the <c>FROM</c> clause, which cannot use the columns of its other tables.</summary>
        public Dictionary<string, double> Uses { get; } = new(SqliteNameComparer.Instance);

        public List<Source> Sources { get; } = [];

        /// <summary>The queries and the tables that the expressions read.</summary>
        public List<Source> ExpressionSources { get; } = [];

        public int TokenCount { get; set; }

        /// <summary>The number of <c>*</c> and <c>NATURAL</c>: each one uses all the columns.</summary>
        public int AllColumnsUses { get; set; }

        /// <summary>The number of columns of the result used by their number, such as in <c>ORDER BY 1</c>.</summary>
        public int ResultNumberUses { get; set; }

        public bool IsInResult { get; set; } = true;

        /// <summary>The number of copies of an expression of the result, at most.</summary>
        public double MaxResultUses { get; private set; }

        /// <summary>The number of copies of an expression of the sources, at most.</summary>
        public double MaxUses { get; private set; }

        public void AddAlias(string name) => _aliases.Add(name);

        public void AddUse(string name)
        {
            CollectionsMarshal.GetValueRefOrAddDefault(Uses, name, out _)++;
            if (!IsInResult)
            {
                CollectionsMarshal.GetValueRefOrAddDefault(_usesAfterResult, name, out _)++;
            }
        }

        /// <summary>Adds the names that a subquery uses: they can be the columns of the queries that contain it.</summary>
        public void AddUses(QueryPart part, bool isExpression)
        {
            Add(isExpression ? Uses : _escapedUses, part.Uses, 1);
            Add(isExpression ? Uses : _escapedUses, part._escapedUses, part.MaxUses);
            if (isExpression && !IsInResult)
            {
                Add(_usesAfterResult, part.Uses, 1);
                Add(_usesAfterResult, part._escapedUses, part.MaxUses);
            }

            static void Add(Dictionary<string, double> uses, Dictionary<string, double> other, double factor)
            {
                foreach (var (name, count) in other)
                {
                    CollectionsMarshal.GetValueRefOrAddDefault(uses, name, out _) += count * factor;
                }
            }
        }

        public void Complete()
        {
            // An alias of the result can be used after it, such as in the WHERE clause: SQLite copies its expression too
            var aliasUses = (double)ResultNumberUses;
            foreach (var alias in _aliases)
            {
                aliasUses = Math.Max(aliasUses, _usesAfterResult.GetValueOrDefault(alias) + ResultNumberUses);
            }

            var uses = 0d;
            foreach (var count in Uses.Values)
            {
                uses = Math.Max(uses, count);
            }

            MaxResultUses = 1 + aliasUses;
            MaxUses = Math.Max(1, uses + AllColumnsUses) * MaxResultUses;
        }
    }

    private enum TokenKind
    {
        End,
        Name,
        QuotedName,
        String,
        Number,
        Symbol,
    }

    [StructLayout(LayoutKind.Auto)]
    private readonly record struct Token(TokenKind Kind, string Text)
    {
        /// <summary>Gets a value indicating whether the token can be the name of a table.</summary>
        public bool IsTableName => Kind is TokenKind.Name or TokenKind.QuotedName or TokenKind.String;

        /// <summary>Gets a value indicating whether the token ends an operand: a name that follows it is an alias.</summary>
        public bool EndsOperand => Kind switch
        {
            TokenKind.Name => !Keywords.Contains(Text),
            TokenKind.QuotedName or TokenKind.String or TokenKind.Number => true,
            _ => Text is ")",
        };

        public bool IsSymbol(string symbol) => Kind is TokenKind.Symbol && Text == symbol;

        public bool IsKeyword(string keyword) => Kind is TokenKind.Name && Text.Equals(keyword, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>What a pair of parentheses contains: a query, or a part of an expression or of a <c>FROM</c> clause.</summary>
    private sealed class Scope
    {
        /// <summary>The query that the scope contains, or <see langword="null"/>.</summary>
        public Query? Query { get; init; }

        /// <summary>The part of the query that is read. A query has none before its first <c>SELECT</c>.</summary>
        public QueryPart? Part { get; set; }

        /// <summary>A value indicating whether the query is a part of an expression, which can use the columns of the queries that contain it.</summary>
        public bool IsExpression { get; init; }

        public bool IsInFrom { get; set; }

        /// <summary>A value indicating whether the next name is the one of a table.</summary>
        public bool ExpectsSource { get; set; }

        /// <summary>A value indicating whether the next name is the one of a table that an expression reads, such as <c>x IN table</c>.</summary>
        public bool ExpectsExpressionSource { get; set; }

        /// <summary>The name of the common table expression whose query is next.</summary>
        public string? CommonTableName { get; set; }
    }

    private sealed class Parser(string sql, string view)
    {
        private readonly Dictionary<string, List<Query>> _commonTables = new(SqliteNameComparer.Instance);
        private readonly Stack<Scope> _scopes = new();
        private readonly List<Token> _tokens = Tokenize(sql);
        private int _queryDepth;

        public Query Parse()
        {
            // CREATE VIEW name (columns) AS SELECT ...
            var index = 0;
            var parentheses = 0;
            while (_tokens[index].Kind is not TokenKind.End && !(parentheses is 0 && _tokens[index].IsKeyword("AS")))
            {
                parentheses += _tokens[index].IsSymbol("(") ? 1 : _tokens[index].IsSymbol(")") ? -1 : 0;
                index++;
            }

            var query = new Query(_commonTables);
            _queryDepth = 1;
            _scopes.Push(new Scope { Query = query });
            for (index++; index < _tokens.Count && _tokens[index].Kind is not TokenKind.End; index++)
            {
                Read(index);
            }

            // SQLite rejects a view whose parentheses are not closed
            while (_scopes.Count > 0)
            {
                Close();
            }

            return query;
        }

        private void Read(int index)
        {
            var token = _tokens[index];
            if (token.IsSymbol("("))
            {
                Open(index);
                return;
            }

            if (token.IsSymbol(")"))
            {
                // The first scope is the one of the view, which has no parenthesis
                if (_scopes.Count > 1)
                {
                    Close();
                }

                return;
            }

            var scope = _scopes.Peek();
            var previous = _tokens[index - 1];
            if (scope.Query is not null && (token.IsKeyword("SELECT") || token.IsKeyword("VALUES")) && !previous.IsSymbol("."))
            {
                scope.Part?.Complete();
                scope.Part = new QueryPart();
                scope.Query.Parts.Add(scope.Part);
                scope.IsInFrom = scope.ExpectsSource = scope.ExpectsExpressionSource = false;
                return;
            }

            if (scope.Part is null)
            {
                // WITH name (columns) AS (SELECT ...), ...
                if (token.IsTableName && (previous.IsKeyword("WITH") || previous.IsKeyword("RECURSIVE") || previous.IsSymbol(",")))
                {
                    scope.CommonTableName = token.Text;
                }

                return;
            }

            scope.Part.TokenCount++;
            switch (token.Kind)
            {
                case TokenKind.Symbol when token.Text is "," && scope.IsInFrom:
                    scope.ExpectsSource = true;
                    break;

                case TokenKind.Symbol when token.Text is "*" && (previous.IsSymbol(".") || previous.IsSymbol(",") || previous.IsKeyword("SELECT") || previous.IsKeyword("DISTINCT") || previous.IsKeyword("ALL")):
                    scope.Part.AllColumnsUses++;
                    break;

                case TokenKind.Number when scope.Query is not null && !scope.Part.IsInResult && (previous.IsSymbol(",") || previous.IsKeyword("BY")):
                    scope.Part.ResultNumberUses++;
                    break;

                case TokenKind.Name or TokenKind.QuotedName or TokenKind.String:
                    ReadName(scope, scope.Part, index);
                    break;
            }
        }

        private void ReadName(Scope scope, QueryPart part, int index)
        {
            var token = _tokens[index];
            var previous = _tokens[index - 1];
            var next = _tokens[index + 1];

            // The name of a schema or of a table, before the one of a table or of a column
            if (next.IsSymbol("."))
                return;

            if (scope.ExpectsSource)
            {
                scope.ExpectsSource = false;
                part.Sources.Add(CreateSource(token, next));
                return;
            }

            if (scope.ExpectsExpressionSource)
            {
                scope.ExpectsExpressionSource = false;
                part.ExpressionSources.Add(CreateSource(token, next));
                return;
            }

            if (token.Kind is TokenKind.Name && !previous.IsSymbol(".") && ReadKeyword(scope, part, index))
                return;

            if (previous.IsKeyword("AS") || previous.EndsOperand)
            {
                part.AddAlias(token.Text);
            }
            else if (token.Kind is not TokenKind.String && !next.IsSymbol("("))
            {
                part.AddUse(token.Text);
            }

            static Source CreateSource(Token name, Token next)
            {
                var isFunction = next.IsSymbol("(") && !name.Text.Equals(TableList, StringComparison.OrdinalIgnoreCase);
                return new Source(isFunction ? null : name.Text, Query: null);
            }
        }

        private bool ReadKeyword(Scope scope, QueryPart part, int index)
        {
            switch (_tokens[index].Text.ToUpperInvariant())
            {
                // "IS DISTINCT FROM" is an operator
                case "FROM" when !_tokens[index - 1].IsKeyword("DISTINCT"):
                    part.IsInResult = false;
                    scope.IsInFrom = scope.ExpectsSource = true;
                    return true;

                case "JOIN" when scope.IsInFrom:
                    scope.ExpectsSource = true;
                    return true;

                case "NATURAL" when scope.IsInFrom:
                    part.AllColumnsUses++;
                    return true;

                case "IN":
                    scope.ExpectsExpressionSource = !_tokens[index + 1].IsSymbol("(");
                    return true;

                case "WHERE" or "GROUP" or "HAVING" or "ORDER" or "LIMIT":
                    if (scope.Query is not null)
                    {
                        part.IsInResult = false;
                    }

                    scope.IsInFrom = false;
                    return true;

                default:
                    return false;
            }
        }

        private void Open(int index)
        {
            var parent = _scopes.Peek();
            if (!IsQuery(index + 1))
            {
                _scopes.Push(new Scope { Part = parent.Part, IsInFrom = parent.ExpectsSource, ExpectsSource = parent.ExpectsSource });
                parent.ExpectsSource = parent.ExpectsExpressionSource = false;
                return;
            }

            if (++_queryDepth > MaxDepth)
                throw new FormatException($"The view '{view}' has too many nested queries.");

            var query = new Query(_commonTables);
            var isExpression = parent.Part is not null && !parent.ExpectsSource;
            if (parent.Part is null)
            {
                (CollectionsMarshal.GetValueRefOrAddDefault(_commonTables, parent.CommonTableName ?? "", out _) ??= []).Add(query);
            }
            else
            {
                (isExpression ? parent.Part.ExpressionSources : parent.Part.Sources).Add(new Source(Name: null, query));
            }

            parent.ExpectsSource = parent.ExpectsExpressionSource = false;
            _scopes.Push(new Scope { Query = query, IsExpression = isExpression });
        }

        private void Close()
        {
            var scope = _scopes.Pop();
            if (scope.Query is null)
                return;

            _queryDepth--;
            scope.Part?.Complete();
            if (_scopes.TryPeek(out var parent) && parent.Part is { } parentPart)
            {
                foreach (var part in scope.Query.Parts)
                {
                    parentPart.AddUses(part, scope.IsExpression);
                }
            }
        }

        // WITH is also a name, such as in "f(with, 1)"
        private bool IsQuery(int index) => _tokens[index].IsKeyword("SELECT")
            || (_tokens[index].IsKeyword("VALUES") && _tokens[index + 1].IsSymbol("("))
            || (_tokens[index].IsKeyword("WITH") && _tokens[index + 1].IsTableName);

        public static List<Token> Tokenize(string sql)
        {
            var tokens = new List<Token>();
            var index = 0;
            while (index < sql.Length)
            {
                var c = sql[index];
                var next = index + 1 < sql.Length ? sql[index + 1] : '\0';
                var start = index;

                // SQLite also ignores a byte order mark before a token, and a vertical tab after another space
                if (c is ' ' or '\t' or '\r' or '\n' or '\f' or '\v' or '\uFEFF')
                {
                    index++;
                }
                else if (c is '-' && next is '-')
                {
                    index = Find("\n", index);
                }
                else if (c is '/' && next is '*')
                {
                    index = Find("*/", index + 2);
                }
                else if (c is '\'' || (c is 'x' or 'X' && next is '\''))
                {
                    var isBlob = c is not '\'';
                    var text = ReadQuoted(isBlob ? '\'' : c, isBlob ? 1 : 0);
                    tokens.Add(new Token(isBlob ? TokenKind.Number : TokenKind.String, text));
                }
                else if (c is '"' or '`')
                {
                    tokens.Add(new Token(TokenKind.QuotedName, ReadQuoted(c, 0)));
                }
                else if (c is '[')
                {
                    index = Find("]", index);
                    tokens.Add(new Token(TokenKind.QuotedName, sql[(start + 1)..Math.Max(start + 1, index - 1)]));
                }
                else if (IsNameCharacter(c))
                {
                    while (index < sql.Length && IsNameCharacter(sql[index]))
                    {
                        index++;
                    }

                    tokens.Add(new Token(char.IsAsciiDigit(c) ? TokenKind.Number : TokenKind.Name, sql[start..index]));
                }
                else
                {
                    index++;
                    tokens.Add(new Token(TokenKind.Symbol, char.ToString(c)));
                }
            }

            // The parser reads up to two tokens after the current one
            tokens.Add(new Token(TokenKind.End, ""));
            tokens.Add(new Token(TokenKind.End, ""));
            return tokens;

            int Find(string end, int from)
            {
                var position = sql.IndexOf(end, from, StringComparison.Ordinal);
                return position < 0 ? sql.Length : position + end.Length;
            }

            // A quote is written twice in the text that it delimits
            string ReadQuoted(char quote, int prefixLength)
            {
                var content = index + prefixLength + 1;
                index = content;
                while (index < sql.Length && (sql[index] != quote || (index + 1 < sql.Length && sql[index + 1] == quote)))
                {
                    index += sql[index] == quote ? 2 : 1;
                }

                var text = sql[content..Math.Min(index, sql.Length)];
                index = Math.Min(index + 1, sql.Length);
                var delimiter = quote.ToString(CultureInfo.InvariantCulture);
                return text.Contains(quote, StringComparison.Ordinal) ? text.Replace(delimiter + delimiter, delimiter, StringComparison.Ordinal) : text;
            }
        }

        private static bool IsNameCharacter(char c) => char.IsAsciiLetterOrDigit(c) || c is '_' or '$' || c >= 0x80;
    }
}
