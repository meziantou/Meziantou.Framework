using System.Collections.Frozen;
using System.Linq.Expressions;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Security;
using System.Xml;
using System.Xml.Linq;
using System.Xml.Schema;
using System.Xml.XPath;
using Meziantou.Framework.Tds.Handler;
using Microsoft.SqlServer.Management.SqlParser.SqlCodeDom;
using SqlParser = Microsoft.SqlServer.Management.SqlParser.Parser.Parser;
using SqlParserException = Microsoft.SqlServer.Management.SqlParser.SqlParserException;
using SqlParseResult = Microsoft.SqlServer.Management.SqlParser.Parser.ParseResult;
using SqlParserParseOptions = Microsoft.SqlServer.Management.SqlParser.Parser.ParseOptions;

namespace Meziantou.Framework.Tds.QueryEngine;

[SuppressMessage("Performance", "CA1859:Use concrete types when possible for improved performance", Justification = "Query translation helpers intentionally use abstract return types for flexibility.")]
[RequiresUnreferencedCode(TdsQueryEngine.RequiresUnreferencedCodeMessage)]
[RequiresDynamicCode(TdsQueryEngine.RequiresDynamicCodeMessage)]
internal sealed partial class TdsQueryEngineExecutor
{
    private sealed class QueryExecutionContext
    {
        public QueryExecutionContext(TdsQueryContext queryContext, IReadOnlyDictionary<string, TdsQueryRoot> queryRoots, CancellationToken cancellationToken)
        {
            ArgumentNullException.ThrowIfNull(queryContext);
            ArgumentNullException.ThrowIfNull(queryRoots);

            QueryContext = queryContext;
            QueryRoots = queryRoots;
            CancellationToken = cancellationToken;
            XmlMethodContext = new XmlMethodContext(cancellationToken);
            ResolvedQueryRoots = new Dictionary<string, IQueryable>(StringComparer.OrdinalIgnoreCase);
        }

        public TdsQueryContext QueryContext { get; }

        public CancellationToken CancellationToken { get; }

        public XmlMethodContext XmlMethodContext { get; }

        public IReadOnlyDictionary<string, TdsQueryRoot> QueryRoots { get; }

        public IDictionary<string, IQueryable> ResolvedQueryRoots { get; }

        private int _depth;

        /// <summary>Enters a level of the statement. The translation is recursive, so its depth is limited.</summary>
        public void EnterLevel()
        {
            if (++_depth > MaxStatementDepth || !RuntimeHelpers.TryEnsureSufficientExecutionStack())
            {
                throw TooComplexError.Create();
            }
        }

        /// <summary>Exits a level. It is not called when the translation fails, as the statement is then rejected.</summary>
        public void ExitLevel() => _depth--;
    }

    private readonly TdsQueryEngineOptions _options;
    private readonly FrozenDictionary<string, TdsQueryRoot> _queryRoots;
    private readonly FrozenDictionary<string, KeyValuePair<string, Delegate>> _storedProcedures;
    private readonly FrozenDictionary<string, TdsQueryScalarFunction> _scalarFunctions;
    private readonly FrozenDictionary<string, XmlSchemaSet> _xmlSchemaCollections;

    public TdsQueryEngineExecutor(TdsQueryEngineOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);

        _options = options;

        // The option collections are plain mutable dictionaries handed out through the public API, and they are
        // read from every connection thread. Snapshot them once so a late registration cannot race an in-flight
        // query, and so the query-root lookup is not rebuilt per request.
        _queryRoots = BuildQueryRoots(options.QueryRoots);
        _storedProcedures = options.StoredProcedures.ToFrozenDictionary(item => item.Key, StringComparer.OrdinalIgnoreCase);
        _scalarFunctions = options.ScalarFunctions.ToFrozenDictionary(StringComparer.OrdinalIgnoreCase);
        _xmlSchemaCollections = options.XmlSchemaCollections.ToFrozenDictionary(StringComparer.OrdinalIgnoreCase);
    }

    private static FrozenDictionary<string, TdsQueryRoot> BuildQueryRoots(IEnumerable<TdsQueryRoot> queryRoots)
    {
        var result = new Dictionary<string, TdsQueryRoot>(StringComparer.OrdinalIgnoreCase);
        foreach (var queryRoot in queryRoots)
        {
            // First registration wins, matching the previous behaviour.
            _ = result.TryAdd(queryRoot.Name, queryRoot);
        }

        return result.ToFrozenDictionary(StringComparer.OrdinalIgnoreCase);
    }

    public async ValueTask<TdsQueryResult> ExecuteAsync(TdsQueryContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);

        var queryExecutionContext = CreateQueryExecutionContext(context, cancellationToken);
        try
        {
            if (!context.HasCompleteParameters)
            {
                throw new TdsQueryEngineException("The request contains a parameter whose type could not be decoded, so the parameter list is incomplete.");
            }

            if (context.RequestType == TdsQueryRequestType.Rpc && !string.Equals(context.ProcedureName, "sp_executesql", StringComparison.OrdinalIgnoreCase))
            {
                return await ExecuteStoredProcedureAsync(context, cancellationToken).ConfigureAwait(false);
            }

            var commandText = GetCommandText(context);
            var parameters = GetSqlParameters(context);
            return await ExecuteTextQueryAsync(commandText, parameters, queryExecutionContext, cancellationToken).ConfigureAwait(false);
        }
        catch (TdsQueryAuthorizationException ex)
        {
            var error = _options.NotAuthorizedErrorFactory(context, ex.ResourceKind, ex.ResourceName)
                ?? throw new InvalidOperationException("The not-authorized error factory returned null.", ex);
            return TdsQueryResult.FromError(error);
        }
        catch (TdsQueryEngineException ex)
        {
            return TdsQueryResult.FromError(new TdsQueryError
            {
                Number = ex.ErrorNumber,
                State = 1,
                Class = 16,
                Message = ex.Message,
                Exception = ex.InnerException,
            });
        }
    }

    private QueryExecutionContext CreateQueryExecutionContext(TdsQueryContext queryContext, CancellationToken cancellationToken)
    {
        return new QueryExecutionContext(queryContext, _queryRoots, cancellationToken);
    }

    private async ValueTask<TdsQueryResult> ExecuteStoredProcedureAsync(TdsQueryContext context, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(context.ProcedureName))
        {
            throw new TdsQueryEngineException("The RPC request does not specify a stored procedure name.");
        }

        if (!_storedProcedures.TryGetValue(context.ProcedureName, out var storedProcedure))
        {
            throw new TdsQueryEngineException($"Unknown stored procedure '{context.ProcedureName}'.");
        }

        // The registered name, as the client chooses the casing of the name it sends
        EnsureAuthorized(context, TdsQueryEngineResourceKind.StoredProcedure, storedProcedure.Key);
        var value = await InvokeStoredProcedureAsync(storedProcedure.Value, context, cancellationToken).ConfigureAwait(false);
        return TdsQueryResultBuilder.FromValue(value);
    }

    private void EnsureAuthorized(TdsQueryContext context, TdsQueryEngineResourceKind resourceKind, string resourceName)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentException.ThrowIfNullOrWhiteSpace(resourceName);

        if (!_options.IsAuthorized(context, resourceKind, resourceName))
        {
            throw new TdsQueryAuthorizationException(resourceKind, resourceName);
        }
    }

    private static async ValueTask<object?> InvokeStoredProcedureAsync(Delegate storedProcedure, TdsQueryContext context, CancellationToken cancellationToken)
    {
        var methodParameters = storedProcedure.Method.GetParameters();
        var arguments = new object?[methodParameters.Length];
        for (var i = 0; i < methodParameters.Length; i++)
        {
            var parameter = methodParameters[i];
            if (parameter.ParameterType == typeof(TdsQueryContext))
            {
                arguments[i] = context;
                continue;
            }

            if (parameter.ParameterType == typeof(CancellationToken))
            {
                arguments[i] = cancellationToken;
                continue;
            }

            var queryParameter = context.Parameters.FirstOrDefault(candidate => string.Equals(NormalizeName(candidate.Name), NormalizeName(parameter.Name), StringComparison.OrdinalIgnoreCase));
            if (queryParameter is null)
            {
                if (parameter.HasDefaultValue)
                {
                    arguments[i] = parameter.DefaultValue;
                    continue;
                }

                throw new TdsQueryEngineException($"Missing value for stored procedure parameter '{parameter.Name}'.");
            }

            arguments[i] = ConvertValue(queryParameter.Value, parameter.ParameterType);
        }

        var result = storedProcedure.DynamicInvoke(arguments);
        return await UnwrapAsyncResult(result).ConfigureAwait(false);
    }

    private static async ValueTask<object?> UnwrapAsyncResult(object? result)
    {
        if (result is null)
        {
            return null;
        }

        if (result is Task task)
        {
            await task.ConfigureAwait(false);
            return task.GetType().IsGenericType ? task.GetType().GetProperty(nameof(Task<object>.Result))?.GetValue(task) : null;
        }

        if (result is ValueTask valueTask)
        {
            await valueTask.ConfigureAwait(false);
            return null;
        }

        var resultType = result.GetType();
        if (resultType.IsGenericType && resultType.GetGenericTypeDefinition() == typeof(ValueTask<>))
        {
            var valueTaskAsTask = (Task)resultType.GetMethod(nameof(ValueTask<object>.AsTask))!.Invoke(result, [])!;
            await valueTaskAsTask.ConfigureAwait(false);
            return valueTaskAsTask.GetType().GetProperty(nameof(Task<object>.Result))?.GetValue(valueTaskAsTask);
        }

        return result;
    }

    private async ValueTask<TdsQueryResult> ExecuteTextQueryAsync(string commandText, IReadOnlyDictionary<string, TdsQueryParameter> parameters, QueryExecutionContext queryExecutionContext, CancellationToken cancellationToken)
    {
        // All the statements are translated before the first one runs, so an invalid statement runs none of them
        var statements = ParseStatements(commandText);
        var translatedStatements = statements.Select(statement => TranslateStatement(statement, parameters, queryExecutionContext)).ToArray();
        var result = new TdsQueryResult();
        var dataModified = false;
        for (var i = 0; i < statements.Count; i++)
        {
            // A query root can return a snapshot of its rows, so the statements that follow a change read the query
            // roots again, to see the new rows
            var translatedStatement = dataModified
                ? TranslateStatement(statements[i], parameters, CreateQueryExecutionContext(queryExecutionContext.QueryContext, cancellationToken))
                : translatedStatements[i];
            IReadOnlyList<object?>? rows = null;
            long recordsAffected = 0;
            try
            {
                if (translatedStatement.Query is not null)
                {
                    rows = await _options.MaterializeAsync(translatedStatement.Query, cancellationToken).ConfigureAwait(false);
                }
                else
                {
                    recordsAffected = await translatedStatement.ExecuteAsync!(cancellationToken).ConfigureAwait(false);
                }
            }
            catch (Exception ex) when (ex is ArithmeticException or FormatException or InvalidCastException or XPathException)
            {
                // Only running the query tells whether a value divides by zero, overflows, or cannot be converted
                throw CreateEvaluationError(ex);
            }

            if (translatedStatement.Query is not null)
            {
                result.ResultSets.Add(TdsQueryResultBuilder.CreateResultSet(rows!, translatedStatement.Query.ElementType));
            }
            else
            {
                // As SQL Server, the count of the request is the sum of the rows modified by its statements
                result.RecordsAffected = (result.RecordsAffected ?? 0) + recordsAffected;
                dataModified |= recordsAffected > 0;
            }
        }

        return result;
    }

    private static TdsQueryEngineException CreateEvaluationError(Exception exception)
    {
        // The numbers are the ones SQL Server reports for these errors
        return exception switch
        {
            DivideByZeroException => new TdsQueryEngineException("Divide by zero error encountered.", errorNumber: 8134, innerException: exception),
            ArithmeticException => new TdsQueryEngineException("Arithmetic overflow error.", errorNumber: 8115, innerException: exception),
            XPathException => new TdsQueryEngineException($"The XQuery expression cannot be evaluated: {exception.Message}"),

            // The message of the exception can contain a value of a row, which the client may not be allowed to read
            _ => new TdsQueryEngineException("Conversion failed when converting a value.", innerException: exception),
        };
    }

    private static SqlParseResult ParseSql(string sql)
    {
        // Any parse error rejects the query, so the parser does not need to recover from it. Its error recovery is a
        // best-first search that grows exponentially with the number of tokens after the error in some contexts, e.g.
        // a CASE expression followed by 20 invalid characters takes seconds to parse.
        var options = new SqlParserParseOptions { IsErrorRecoveryEnabled = false };
        return SqlParser.Parse(sql, options, out _);
    }

    private static SqlStatementCollection ParseStatements(string commandText)
    {
        SqlParseResult parseResult;
        try
        {
            parseResult = ParseSql(commandText);
        }
        catch (SqlParserException)
        {
            // The parser fails on some invalid statements instead of reporting a parse error, e.g. SqlParserInternalParserError
            // wrapping a NullReferenceException for "SELECT ISJSON( FETCH NEXT x FROM t"
            throw new TdsQueryEngineException("Invalid SQL query.");
        }

        if (parseResult.Errors.Any() || parseResult.ParseErrors.Any())
        {
            throw new TdsQueryEngineException("Invalid SQL query.");
        }

        // "GO" separates batches in client tools and is not part of T-SQL, so a request holds one batch
        if (parseResult.Script.Batches.Count != 1 || parseResult.Script.Batches[0].Statements.Count == 0)
        {
            throw new TdsQueryEngineException(UnsupportedStatementMessage);
        }

        return parseResult.Script.Batches[0].Statements;
    }

    private TranslatedStatement TranslateStatement(SqlStatement statement, IReadOnlyDictionary<string, TdsQueryParameter> parameters, QueryExecutionContext queryExecutionContext)
    {
        return statement switch
        {
            SqlSelectStatement selectStatement => new TranslatedStatement(TranslateSelectStatement(selectStatement, parameters, queryExecutionContext), ExecuteAsync: null),
            SqlInsertStatement insertStatement => new TranslatedStatement(Query: null, TranslateInsertStatement(insertStatement, parameters, queryExecutionContext)),
            SqlUpdateStatement updateStatement => new TranslatedStatement(Query: null, TranslateUpdateStatement(updateStatement, parameters, queryExecutionContext)),
            SqlDeleteStatement deleteStatement => new TranslatedStatement(Query: null, TranslateDeleteStatement(deleteStatement, parameters, queryExecutionContext)),
            _ => throw new TdsQueryEngineException(UnsupportedStatementMessage),
        };
    }

    private IQueryable TranslateSelectStatement(SqlSelectStatement selectStatement, IReadOnlyDictionary<string, TdsQueryParameter> parameters, QueryExecutionContext queryExecutionContext)
    {
        var cteRoots = BuildCteRoots(selectStatement.QueryWithClause, GetMaxRecursion(selectStatement), parameters, queryExecutionContext);
        return TranslateSelectSpecification(selectStatement.SelectSpecification, parameters, cteRoots, queryExecutionContext);
    }

    /// <param name="columnNames">The names of the selected columns, by position, when they come from another statement (the column list of an INSERT statement).</param>
    private IQueryable TranslateSelectSpecification(SqlSelectSpecification selectSpecification, IReadOnlyDictionary<string, TdsQueryParameter> parameters, IReadOnlyDictionary<string, TdsQueryRoot> cteRoots, QueryExecutionContext queryExecutionContext, PositionalColumnNames? columnNames = null)
    {
        if (selectSpecification.ForClause is not null)
        {
            throw new TdsQueryEngineException("The SQL query uses a SELECT feature that is not supported.");
        }

        IQueryable query;
        if (selectSpecification.QueryExpression is SqlQuerySpecification querySpecification)
        {
            query = TranslateQuerySpecification(querySpecification, selectSpecification.OrderByClause, parameters, cteRoots, queryExecutionContext, columnNames);
        }
        else
        {
            query = TranslateQueryExpression(selectSpecification.QueryExpression, parameters, cteRoots, queryExecutionContext, columnNames);
            if (selectSpecification.OrderByClause is not null)
            {
                query = ApplyOrderBy(CreateProjectionSource(query), selectSpecification.OrderByClause, parameters, cteRoots, queryExecutionContext).Query;
                query = ApplyOffsetFetch(query, selectSpecification.OrderByClause, parameters);
            }
        }

        return PrepareQuery(query, queryExecutionContext.CancellationToken);
    }

    private IReadOnlyDictionary<string, TdsQueryRoot> BuildCteRoots(SqlQueryWithClause? withClause, int maxRecursion, IReadOnlyDictionary<string, TdsQueryParameter> parameters, QueryExecutionContext queryExecutionContext)
    {
        var result = new Dictionary<string, TdsQueryRoot>(StringComparer.OrdinalIgnoreCase);
        if (withClause is null)
        {
            return result;
        }

        foreach (var cte in withClause.CommonTableExpressions)
        {
            var cteName = cte.Name.Value;
            IQueryable query;
            if (IsRecursiveCommonTableExpression(cte))
            {
                query = TranslateRecursiveCommonTableExpression(cte, maxRecursion, parameters, result, queryExecutionContext);
            }
            else
            {
                query = TranslateQueryExpression(cte.QueryExpression, parameters, result, queryExecutionContext);
                if (cte.ColumnList is not null && cte.ColumnList.Count > 0)
                {
                    query = ApplyColumnList(query, cte.ColumnList, scopeName: "CTE");
                }
            }

            // The SQL parser only reports syntax errors, and a repeated CTE name is a semantic one, so the
            // statement parses and lands here. Dictionary.Add would throw ArgumentException straight out of the
            // engine, past the catch in ExecuteAsync.
            if (!result.TryAdd(cteName, new TdsQueryRoot(cteName, query)))
            {
                throw new TdsQueryEngineException($"Duplicate common table expression name '{cteName}'.");
            }
        }

        return result;
    }

    private static IQueryable ApplyColumnList(IQueryable query, SqlIdentifierCollection columnList, string scopeName)
    {
        var members = GetReadableMembers(query.ElementType);
        if (members.Count != columnList.Count)
        {
            throw new TdsQueryEngineException($"{scopeName} column list count must match the number of projected columns.");
        }

        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var projectionMembers = new List<TdsProjectionMember>(columnList.Count);
        foreach (var (column, member) in columnList.Zip(members))
        {
            if (!names.Add(column.Value))
            {
                throw new TdsQueryEngineException($"Duplicate {scopeName} column name '{column.Value}'.");
            }

            projectionMembers.Add(new TdsProjectionMember(column.Value, GetMemberType(member)));
        }

        var projectionType = TdsProjectionTypeFactory.GetProjectionType(projectionMembers);
        var parameter = Expression.Parameter(query.ElementType, "row");
        var bindings = new List<MemberBinding>(columnList.Count);
        for (var i = 0; i < columnList.Count; i++)
        {
            var memberAccess = BuildMemberAccess(parameter, members[i]);
            bindings.Add(Expression.Bind(projectionType.GetProperty(columnList[i].Value)!, memberAccess));
        }

        var body = Expression.MemberInit(Expression.New(projectionType), bindings);
        var call = Expression.Call(
            typeof(Queryable),
            nameof(Queryable.Select),
            [query.ElementType, projectionType],
            query.Expression,
            Expression.Quote(Expression.Lambda(body, parameter)));

        return query.Provider.CreateQuery(call);
    }

    private IQueryable TranslateQueryExpression(SqlQueryExpression queryExpression, IReadOnlyDictionary<string, TdsQueryParameter> parameters, IReadOnlyDictionary<string, TdsQueryRoot> cteRoots, QueryExecutionContext queryExecutionContext, PositionalColumnNames? columnNames = null)
    {
        queryExecutionContext.EnterLevel();
        var query = queryExpression switch
        {
            SqlQuerySpecification querySpecification => TranslateQuerySpecification(querySpecification, orderByOverride: null, parameters, cteRoots, queryExecutionContext, columnNames),
            SqlBinaryQueryExpression binaryQueryExpression => TranslateBinaryQueryExpression(binaryQueryExpression, parameters, cteRoots, queryExecutionContext, columnNames),
            _ => throw new TdsQueryEngineException("Only query specifications and UNION query expressions are supported."),
        };
        queryExecutionContext.ExitLevel();
        return query;
    }

    private IQueryable TranslateBinaryQueryExpression(SqlBinaryQueryExpression queryExpression, IReadOnlyDictionary<string, TdsQueryParameter> parameters, IReadOnlyDictionary<string, TdsQueryRoot> cteRoots, QueryExecutionContext queryExecutionContext, PositionalColumnNames? columnNames)
    {
        var left = TranslateQueryExpression(queryExpression.Left, parameters, cteRoots, queryExecutionContext, columnNames);
        var right = TranslateQueryExpression(queryExpression.Right, parameters, cteRoots, queryExecutionContext, columnNames);
        if (columnNames is not null && left.ElementType != right.ElementType)
        {
            // The columns match by position: the first query names them, and the others can use other names
            _ = TryConvertToCommonRowType(ref left, ref right);
        }

        if (left.ElementType != right.ElementType)
        {
            throw new TdsQueryEngineException("UNION query expressions must project the same columns and types.");
        }

        var methodName = queryExpression.Operator switch
        {
            SqlBinaryQueryOperatorType.Union => nameof(Queryable.Union),
            SqlBinaryQueryOperatorType.UnionAll => nameof(Queryable.Concat),
            _ => throw new TdsQueryEngineException($"Set operator '{queryExpression.Operator}' is not supported."),
        };
        var call = Expression.Call(
            typeof(Queryable),
            methodName,
            [left.ElementType],
            left.Expression,
            right.Expression);

        return left.Provider.CreateQuery(call);
    }

    /// <param name="columnNames">The names of the selected columns, by position, when they come from another query or statement (the anchor of a recursive common table expression, the column list of an INSERT statement).</param>
    private IQueryable TranslateQuerySpecification(SqlQuerySpecification querySpecification, SqlOrderByClause? orderByOverride, IReadOnlyDictionary<string, TdsQueryParameter> parameters, IReadOnlyDictionary<string, TdsQueryRoot> cteRoots, QueryExecutionContext queryExecutionContext, PositionalColumnNames? columnNames = null)
    {
        if (querySpecification.IntoClause is not null ||
            querySpecification.WindowClause is not null ||
            querySpecification.ForClause is not null)
        {
            throw new TdsQueryEngineException("The SQL query uses a SELECT feature that is not supported.");
        }

        var source = BuildSource(querySpecification.FromClause, cteRoots, parameters, queryExecutionContext);
        if (querySpecification.WhereClause?.Expression is not null)
        {
            source = ApplyWhere(source, querySpecification.WhereClause.Expression, parameters, cteRoots, queryExecutionContext);
        }

        var orderByClause = orderByOverride ?? querySpecification.OrderByClause;
        if (querySpecification.GroupByClause is not null)
        {
            var groupedSource = ApplyGroupBy(source, querySpecification.GroupByClause, parameters, cteRoots, queryExecutionContext);
            if (querySpecification.HavingClause?.Expression is not null)
            {
                groupedSource = ApplyHaving(groupedSource, querySpecification.HavingClause.Expression, parameters, cteRoots, queryExecutionContext);
            }

            var groupedProjection = ApplyGroupSelect(groupedSource, querySpecification.SelectClause, parameters, cteRoots, queryExecutionContext, columnNames);
            if (querySpecification.SelectClause.IsDistinct)
            {
                groupedProjection = ApplyDistinct(groupedProjection);
            }

            if (orderByClause is not null)
            {
                var orderedGroupedSource = ApplyOrderBy(CreateProjectionSource(groupedProjection), orderByClause, parameters, cteRoots, queryExecutionContext);
                groupedProjection = ApplyOffsetFetch(orderedGroupedSource.Query, orderByClause, parameters);
            }

            if (querySpecification.SelectClause.Top is not null)
            {
                groupedProjection = ApplyTop(groupedProjection, querySpecification.SelectClause.Top, parameters);
            }

            return groupedProjection;
        }

        if (querySpecification.HavingClause is not null)
        {
            throw new TdsQueryEngineException("HAVING requires GROUP BY.");
        }

        if (orderByClause is not null)
        {
            source = ApplyOrderBy(source, orderByClause, parameters, cteRoots, queryExecutionContext);
        }

        var query = ApplySelect(source, querySpecification.SelectClause, parameters, cteRoots, queryExecutionContext, columnNames);
        if (querySpecification.SelectClause.IsDistinct)
        {
            query = ApplyDistinct(query);
        }

        if (orderByClause is not null)
        {
            query = ApplyOffsetFetch(query, orderByClause, parameters);
        }

        if (querySpecification.SelectClause.Top is not null)
        {
            query = ApplyTop(query, querySpecification.SelectClause.Top, parameters);
        }

        return query;
    }

    private QuerySource BuildSource(SqlFromClause? fromClause, IReadOnlyDictionary<string, TdsQueryRoot> cteRoots, IReadOnlyDictionary<string, TdsQueryParameter> parameters, QueryExecutionContext queryExecutionContext)
    {
        if (fromClause is null || fromClause.TableExpressions.Count != 1)
        {
            throw new TdsQueryEngineException("The SQL query must contain exactly one FROM table expression.");
        }

        return BuildSource(fromClause.TableExpressions[0], cteRoots, parameters, queryExecutionContext);
    }

    private QuerySource BuildSource(SqlTableExpression tableExpression, IReadOnlyDictionary<string, TdsQueryRoot> cteRoots, IReadOnlyDictionary<string, TdsQueryParameter> parameters, QueryExecutionContext queryExecutionContext)
    {
        queryExecutionContext.EnterLevel();
        var source = tableExpression switch
        {
            SqlTableRefExpression tableRefExpression => BuildTableSource(tableRefExpression, cteRoots, queryExecutionContext),
            SqlDerivedTableExpression derivedTableExpression => BuildDerivedTableSource(derivedTableExpression, cteRoots, parameters, queryExecutionContext),
            SqlQualifiedJoinTableExpression joinExpression => BuildJoinSource(joinExpression, cteRoots, parameters, queryExecutionContext),
            SqlUnqualifiedJoinTableExpression unqualifiedJoinExpression => BuildUnqualifiedJoinSource(unqualifiedJoinExpression, cteRoots, parameters, queryExecutionContext),
            _ => throw new TdsQueryEngineException("Only table references, derived tables, INNER JOIN/LEFT JOIN/RIGHT JOIN table expressions, and CROSS APPLY table expressions are supported."),
        };
        queryExecutionContext.ExitLevel();
        return source;
    }

    private QuerySource BuildTableSource(SqlTableRefExpression tableExpression, IReadOnlyDictionary<string, TdsQueryRoot> cteRoots, QueryExecutionContext queryExecutionContext)
    {
        var tableName = tableExpression.ObjectIdentifier.ObjectName.Value;
        if (cteRoots.TryGetValue(tableName, out var cteRoot))
        {
            var cteQuery = queryExecutionContext.QueryContext.ResolveQuery(cteRoot);
            var cteAlias = tableExpression.Alias?.Value ?? tableName;
            return new QuerySource(
                cteQuery,
                cteQuery.ElementType,
                new Dictionary<string, AliasBinding>(StringComparer.OrdinalIgnoreCase)
                {
                    [cteAlias] = new AliasBinding(cteQuery.ElementType, expression => expression),
                });
        }

        if (!queryExecutionContext.QueryRoots.TryGetValue(tableName, out var queryRoot))
        {
            throw new TdsQueryEngineException($"Unknown query root '{tableName}'.");
        }

        var query = ResolveConfiguredQueryRoot(queryExecutionContext, queryRoot);
        var alias = tableExpression.Alias?.Value ?? tableName;
        return new QuerySource(
            query,
            query.ElementType,
            new Dictionary<string, AliasBinding>(StringComparer.OrdinalIgnoreCase)
            {
                [alias] = new AliasBinding(query.ElementType, expression => expression),
            });
    }

    private IQueryable ResolveConfiguredQueryRoot(QueryExecutionContext queryExecutionContext, TdsQueryRoot queryRoot)
    {
        if (queryExecutionContext.ResolvedQueryRoots.TryGetValue(queryRoot.Name, out var query))
        {
            return query;
        }

        EnsureAuthorized(queryExecutionContext.QueryContext, TdsQueryEngineResourceKind.QueryRoot, queryRoot.Name);
        query = queryExecutionContext.QueryContext.ResolveQuery(queryRoot);
        queryExecutionContext.ResolvedQueryRoots.Add(queryRoot.Name, query);
        return query;
    }

    private QuerySource BuildDerivedTableSource(SqlDerivedTableExpression tableExpression, IReadOnlyDictionary<string, TdsQueryRoot> cteRoots, IReadOnlyDictionary<string, TdsQueryParameter> parameters, QueryExecutionContext queryExecutionContext)
    {
        if (tableExpression.Alias is null)
        {
            throw new TdsQueryEngineException("Derived tables must have an alias.");
        }

        var query = TranslateQueryExpression(tableExpression.QueryExpression, parameters, cteRoots, queryExecutionContext);
        if (tableExpression.ColumnList is not null && tableExpression.ColumnList.Count > 0)
        {
            query = ApplyColumnList(query, tableExpression.ColumnList, scopeName: "Derived table");
        }

        var alias = tableExpression.Alias.Value;
        return new QuerySource(
            query,
            query.ElementType,
            new Dictionary<string, AliasBinding>(StringComparer.OrdinalIgnoreCase)
            {
                [alias] = new AliasBinding(query.ElementType, expression => expression),
            });
    }

    private QuerySource BuildJoinSource(SqlQualifiedJoinTableExpression joinExpression, IReadOnlyDictionary<string, TdsQueryRoot> cteRoots, IReadOnlyDictionary<string, TdsQueryParameter> parameters, QueryExecutionContext queryExecutionContext)
    {
        var isLeftJoin = joinExpression.JoinOperator == SqlJoinOperatorType.LeftOuterJoin;
        var isRightJoin = joinExpression.JoinOperator == SqlJoinOperatorType.RightOuterJoin;
        var isFullJoin = joinExpression.JoinOperator == SqlJoinOperatorType.FullOuterJoin;
        if (joinExpression.JoinOperator != SqlJoinOperatorType.InnerJoin && !isLeftJoin && !isRightJoin && !isFullJoin)
        {
            throw new TdsQueryEngineException("Only INNER JOIN, LEFT JOIN, RIGHT JOIN, and FULL JOIN are supported.");
        }

#if !NET11_0_OR_GREATER
        if (isFullJoin)
        {
            throw new TdsQueryEngineException("FULL JOIN requires .NET 11 or later.");
        }
#endif

        var left = BuildSource(joinExpression.Left, cteRoots, parameters, queryExecutionContext);
        var right = BuildSource(joinExpression.Right, cteRoots, parameters, queryExecutionContext);

        // The rows of a join have a member for each alias, so the cost of a chain of joins grows faster than its length
        if (left.Aliases.Count + right.Aliases.Count > MaxTablesPerQuery)
        {
            throw new TdsQueryEngineException($"Too many table names in the query. The maximum allowable is {MaxTablesPerQuery}.", errorNumber: 106);
        }

        // A repeated alias is a semantic error, so it parses, as a repeated CTE name does. Each alias becomes a
        // property of the carrier type, which cannot hold two of them.
        foreach (var alias in right.Aliases.Keys)
        {
            if (left.Aliases.ContainsKey(alias))
            {
                throw new TdsQueryEngineException($"Duplicate alias '{alias}'.");
            }
        }

        if (joinExpression.OnClause?.Expression is not SqlComparisonBooleanExpression { ComparisonOperator: SqlComparisonBooleanExpressionType.Equals } comparison)
        {
            var joinName = isLeftJoin ? "LEFT JOIN" : isRightJoin ? "RIGHT JOIN" : isFullJoin ? "FULL JOIN" : "INNER JOIN";
            throw new TdsQueryEngineException($"{joinName} requires a simple equality ON clause.");
        }

        if (!ReferencesAliases(comparison.Left, left.Aliases) && !ReferencesAliases(comparison.Right, left.Aliases))
        {
            var joinName = isLeftJoin ? "LEFT JOIN" : isRightJoin ? "RIGHT JOIN" : isFullJoin ? "FULL JOIN" : "INNER JOIN";
            throw new TdsQueryEngineException($"{joinName} must compare a column from the left source.");
        }

        var leftParameter = Expression.Parameter(left.RowType, "left");
        var rightParameter = Expression.Parameter(right.RowType, "right");
        var leftKey = ReferencesAliases(comparison.Left, left.Aliases)
            ? BuildScalar(comparison.Left, left.Aliases, leftParameter, parameters, cteRoots, queryExecutionContext)
            : BuildScalar(comparison.Right, left.Aliases, leftParameter, parameters, cteRoots, queryExecutionContext);
        var rightKey = ReferencesAliases(comparison.Left, right.Aliases)
            ? BuildScalar(comparison.Left, right.Aliases, rightParameter, parameters, cteRoots, queryExecutionContext)
            : BuildScalar(comparison.Right, right.Aliases, rightParameter, parameters, cteRoots, queryExecutionContext);

        UnifyComparisonTypes(ref leftKey, ref rightKey);

        // A NULL key never equals another key in SQL. Some LINQ providers match null keys with each other, so the rows
        // whose key is NULL are removed from the sides that do not keep their unmatched rows. A FULL JOIN keeps the
        // unmatched rows of both sides, so it relies on the provider, as LINQ to objects and SQL databases skip NULL keys.
        if (!isFullJoin)
        {
            if (!isLeftJoin && CanJoinKeyBeNull(leftKey))
            {
                left = left with { Query = FilterNullKeys(left, leftKey, leftParameter) };
            }

            if (!isRightJoin && CanJoinKeyBeNull(rightKey))
            {
                right = right with { Query = FilterNullKeys(right, rightKey, rightParameter) };
            }
        }

        var carrierMembers = left.Aliases
            .Select(alias => new TdsProjectionMember(alias.Key, alias.Value.Type))
            .Concat(right.Aliases.Select(alias => new TdsProjectionMember(alias.Key, alias.Value.Type)))
            .ToArray();
        var carrierType = TdsProjectionTypeFactory.GetCarrierType(carrierMembers);
        // The side of an outer join that has no matching row is NULL, so the aliases of a join it contains are NULL too
        var bindings = new List<MemberBinding>();
        foreach (var alias in left.Aliases)
        {
            bindings.Add(Expression.Bind(carrierType.GetProperty(alias.Key)!, BuildCarrierAliasAccess(alias.Value, leftParameter, canBeNull: isRightJoin || isFullJoin)));
        }

        foreach (var alias in right.Aliases)
        {
            bindings.Add(Expression.Bind(carrierType.GetProperty(alias.Key)!, BuildCarrierAliasAccess(alias.Value, rightParameter, canBeNull: isLeftJoin || isFullJoin)));
        }

        var resultBody = Expression.MemberInit(Expression.New(carrierType), bindings);
        var call = isLeftJoin
            ? BuildLeftJoinCall(left, right, leftKey, rightKey, leftParameter, rightParameter, carrierType, resultBody)
            : isRightJoin
                ? BuildRightJoinCall(left, right, leftKey, rightKey, leftParameter, rightParameter, carrierType, resultBody)
                : isFullJoin
                    ? BuildFullJoinCall(left, right, leftKey, rightKey, leftParameter, rightParameter, carrierType, resultBody)
                    : BuildInnerJoinCall(left, right, leftKey, rightKey, leftParameter, rightParameter, carrierType, resultBody);

        var aliases = new Dictionary<string, AliasBinding>(StringComparer.OrdinalIgnoreCase);
        foreach (var member in carrierMembers)
        {
            // An alias of the outer side of a nested join stays nullable, e.g. c in (c RIGHT JOIN o) INNER JOIN n
            var isNullableAlias = isFullJoin ||
                (left.Aliases.TryGetValue(member.Name, out var leftAlias) ? leftAlias.IsNullable || isRightJoin : right.Aliases[member.Name].IsNullable || isLeftJoin);
            aliases.Add(member.Name, new AliasBinding(member.Type, expression => Expression.Property(expression, member.Name), IsNullable: isNullableAlias));
        }

        return new QuerySource(left.Query.Provider.CreateQuery(call), carrierType, aliases);
    }

    private static Expression BuildCarrierAliasAccess(AliasBinding alias, ParameterExpression row, bool canBeNull)
    {
        var access = alias.Access(row);
        if (!canBeNull || access == row || row.Type.IsValueType)
        {
            return access;
        }

        // A struct row of a query root cannot be NULL: it gets its default value, as it does on the outer side of a join
        return Expression.Condition(
            Expression.Equal(row, Expression.Constant(null, row.Type)),
            Expression.Default(access.Type),
            access);
    }

    private static IQueryable FilterNullKeys(QuerySource source, Expression key, ParameterExpression parameter)
    {
        var call = Expression.Call(
            typeof(Queryable),
            nameof(Queryable.Where),
            [source.RowType],
            source.Query.Expression,
            Expression.Quote(Expression.Lambda(BuildIsNotNull(key), parameter)));

        return source.Query.Provider.CreateQuery(call);
    }

    private static bool CanJoinKeyBeNull(Expression key)
    {
        // The key of a non-nullable column is converted to Nullable<T> when the other key is nullable
        return CanBeNull(key is UnaryExpression { NodeType: ExpressionType.Convert or ExpressionType.ConvertChecked } conversion ? conversion.Operand : key);
    }

    private static bool IsNullableValueType(Type type) => Nullable.GetUnderlyingType(type) is not null;

    private static Type MakeNullableType(Type type) => NumericTypes.MakeNullable(type);

    private static MethodCallExpression BuildInnerJoinCall(QuerySource left, QuerySource right, Expression leftKey, Expression rightKey, ParameterExpression leftParameter, ParameterExpression rightParameter, Type carrierType, MemberInitExpression resultBody)
    {
        return Expression.Call(
            typeof(Queryable),
            nameof(Queryable.Join),
            [left.RowType, right.RowType, leftKey.Type, carrierType],
            left.Query.Expression,
            right.Query.Expression,
            Expression.Quote(Expression.Lambda(leftKey, leftParameter)),
            Expression.Quote(Expression.Lambda(rightKey, rightParameter)),
            Expression.Quote(Expression.Lambda(resultBody, leftParameter, rightParameter)));
    }

    private static MethodCallExpression BuildLeftJoinCall(QuerySource left, QuerySource right, Expression leftKey, Expression rightKey, ParameterExpression leftParameter, ParameterExpression rightParameter, Type carrierType, MemberInitExpression resultBody)
    {
        return Expression.Call(
            typeof(Queryable),
            nameof(Queryable.LeftJoin),
            [left.RowType, right.RowType, leftKey.Type, carrierType],
            left.Query.Expression,
            right.Query.Expression,
            Expression.Quote(Expression.Lambda(leftKey, leftParameter)),
            Expression.Quote(Expression.Lambda(rightKey, rightParameter)),
            Expression.Quote(Expression.Lambda(resultBody, leftParameter, rightParameter)));
    }

    private static MethodCallExpression BuildRightJoinCall(QuerySource left, QuerySource right, Expression leftKey, Expression rightKey, ParameterExpression leftParameter, ParameterExpression rightParameter, Type carrierType, MemberInitExpression resultBody)
    {
        return Expression.Call(
            typeof(Queryable),
            nameof(Queryable.RightJoin),
            [left.RowType, right.RowType, leftKey.Type, carrierType],
            left.Query.Expression,
            right.Query.Expression,
            Expression.Quote(Expression.Lambda(leftKey, leftParameter)),
            Expression.Quote(Expression.Lambda(rightKey, rightParameter)),
            Expression.Quote(Expression.Lambda(resultBody, leftParameter, rightParameter)));
    }

    private static MethodCallExpression BuildFullJoinCall(QuerySource left, QuerySource right, Expression leftKey, Expression rightKey, ParameterExpression leftParameter, ParameterExpression rightParameter, Type carrierType, MemberInitExpression resultBody)
    {
#if NET11_0_OR_GREATER
        return Expression.Call(
            typeof(Queryable),
            nameof(Queryable.FullJoin),
            [left.RowType, right.RowType, leftKey.Type, carrierType],
            left.Query.Expression,
            right.Query.Expression,
            Expression.Quote(Expression.Lambda(leftKey, leftParameter)),
            Expression.Quote(Expression.Lambda(rightKey, rightParameter)),
            Expression.Quote(Expression.Lambda(resultBody, leftParameter, rightParameter)),
            Expression.Constant(null, typeof(IEqualityComparer<>).MakeGenericType(leftKey.Type)));
#else
        throw new TdsQueryEngineException("FULL JOIN requires .NET 11 or later.");
#endif
    }

    private QuerySource BuildUnqualifiedJoinSource(SqlUnqualifiedJoinTableExpression joinExpression, IReadOnlyDictionary<string, TdsQueryRoot> cteRoots, IReadOnlyDictionary<string, TdsQueryParameter> parameters, QueryExecutionContext queryExecutionContext)
    {
        if (joinExpression.JoinOperator != SqlJoinOperatorType.CrossApply)
        {
            throw new TdsQueryEngineException("Only CROSS APPLY is supported for unqualified joins.");
        }

        var left = BuildSource(joinExpression.Left, cteRoots, parameters, queryExecutionContext);
        if (joinExpression.Right is not SqlTableValuedFunctionRefExpression tableValuedFunction)
        {
            throw new TdsQueryEngineException("CROSS APPLY currently supports only table-valued function expressions.");
        }

        if (!TryGetMethodInvocation(tableValuedFunction.ObjectIdentifier, out var receiverParts, out var methodName) ||
            !string.Equals(methodName, "nodes", StringComparison.OrdinalIgnoreCase))
        {
            throw new TdsQueryEngineException("CROSS APPLY currently supports only xml.nodes(...) table-valued calls.");
        }

        if (tableValuedFunction.Arguments is not { Count: 1 })
        {
            throw new TdsQueryEngineException("xml.nodes requires exactly one XQuery argument.");
        }

        if (tableValuedFunction.Alias is null)
        {
            throw new TdsQueryEngineException("xml.nodes CROSS APPLY requires a table alias.");
        }

        if (tableValuedFunction.ColumnList is null || tableValuedFunction.ColumnList.Count != 1)
        {
            throw new TdsQueryEngineException("xml.nodes CROSS APPLY requires exactly one output column alias.");
        }

        var rightAlias = tableValuedFunction.Alias.Value;
        if (left.Aliases.ContainsKey(rightAlias))
        {
            throw new TdsQueryEngineException($"Duplicate alias '{rightAlias}'.");
        }

        var rightColumnName = tableValuedFunction.ColumnList[0].Value;
        var rightType = TdsProjectionTypeFactory.GetProjectionType([new TdsProjectionMember(rightColumnName, typeof(SqlXmlValue))]);

        var leftParameter = Expression.Parameter(left.RowType, "left");
        var xmlExpression = BuildColumnByParts(receiverParts, left.Aliases, leftParameter);
        var xqueryExpression = EnsureXQueryArgument(BuildScalar(tableValuedFunction.Arguments[0], left.Aliases, leftParameter, parameters, cteRoots, queryExecutionContext, targetType: typeof(string)), "xml.nodes");
        var nodesCall = Expression.Call(
            typeof(TdsQueryEngineExecutor).GetMethod(nameof(XmlNodesCore), BindingFlags.NonPublic | BindingFlags.Static)!,
            Expression.Convert(xmlExpression, typeof(object)),
            xqueryExpression,
            queryExecutionContext.XmlMethodContext.Capture());

        var xmlNodeParameter = Expression.Parameter(typeof(SqlXmlValue), "xmlNode");
        var rightProjection = Expression.MemberInit(
            Expression.New(rightType),
            Expression.Bind(rightType.GetProperty(rightColumnName)!, xmlNodeParameter));
        var projectedNodes = Expression.Call(
            typeof(Enumerable),
            nameof(Enumerable.Select),
            [typeof(SqlXmlValue), rightType],
            nodesCall,
            Expression.Lambda(rightProjection, xmlNodeParameter));

        var carrierMembers = left.Aliases
            .Select(alias => new TdsProjectionMember(alias.Key, alias.Value.Type))
            .Append(new TdsProjectionMember(rightAlias, rightType))
            .ToArray();
        var carrierType = TdsProjectionTypeFactory.GetCarrierType(carrierMembers);
        var rightParameter = Expression.Parameter(rightType, "right");
        var bindings = new List<MemberBinding>();
        foreach (var alias in left.Aliases)
        {
            bindings.Add(Expression.Bind(carrierType.GetProperty(alias.Key)!, alias.Value.Access(leftParameter)));
        }

        bindings.Add(Expression.Bind(carrierType.GetProperty(rightAlias)!, rightParameter));
        var resultBody = Expression.MemberInit(Expression.New(carrierType), bindings);
        var call = Expression.Call(
            typeof(Queryable),
            nameof(Queryable.SelectMany),
            [left.RowType, rightType, carrierType],
            left.Query.Expression,
            Expression.Quote(Expression.Lambda(projectedNodes, leftParameter)),
            Expression.Quote(Expression.Lambda(resultBody, leftParameter, rightParameter)));

        // The aliases of the outer side of a join in the left source stay nullable
        var aliases = new Dictionary<string, AliasBinding>(StringComparer.OrdinalIgnoreCase);
        foreach (var member in carrierMembers)
        {
            var isNullableAlias = left.Aliases.TryGetValue(member.Name, out var leftAlias) && leftAlias.IsNullable;
            aliases.Add(member.Name, new AliasBinding(member.Type, expression => Expression.Property(expression, member.Name), IsNullable: isNullableAlias));
        }

        return new QuerySource(left.Query.Provider.CreateQuery(call), carrierType, aliases);
    }

    private QuerySource ApplyWhere(QuerySource source, SqlBooleanExpression expression, IReadOnlyDictionary<string, TdsQueryParameter> parameters, IReadOnlyDictionary<string, TdsQueryRoot> cteRoots, QueryExecutionContext queryExecutionContext)
    {
        var parameter = Expression.Parameter(source.RowType, "row");
        var predicate = BuildBoolean(expression, source.Aliases, parameter, parameters, cteRoots, queryExecutionContext);
        var call = Expression.Call(
            typeof(Queryable),
            nameof(Queryable.Where),
            [source.RowType],
            source.Query.Expression,
            Expression.Quote(Expression.Lambda(predicate, parameter)));

        return source with { Query = source.Query.Provider.CreateQuery(call) };
    }

    private QuerySource ApplyOrderBy(QuerySource source, SqlOrderByClause orderByClause, IReadOnlyDictionary<string, TdsQueryParameter> parameters, IReadOnlyDictionary<string, TdsQueryRoot> cteRoots, QueryExecutionContext queryExecutionContext)
    {
        var query = source.Query;
        var first = true;
        foreach (var item in orderByClause.Items)
        {
            var parameter = Expression.Parameter(source.RowType, "row");
            var key = BuildScalar(item.Expression, source.Aliases, parameter, parameters, cteRoots, queryExecutionContext);

            // As SQL Server (error 305), an xml value cannot be sorted: it is not comparable
            if (key.Type == typeof(SqlXmlValue))
                throw new TdsQueryEngineException("The XML data type cannot be compared or sorted, except when using the IS NULL operator.", errorNumber: 305);

            var methodName = (first, item.SortOrder) switch
            {
                (true, SqlSortOrder.Descending) => nameof(Queryable.OrderByDescending),
                (false, SqlSortOrder.Descending) => nameof(Queryable.ThenByDescending),
                (true, _) => nameof(Queryable.OrderBy),
                _ => nameof(Queryable.ThenBy),
            };

            var call = Expression.Call(
                typeof(Queryable),
                methodName,
                [source.RowType, key.Type],
                query.Expression,
                Expression.Quote(Expression.Lambda(key, parameter)));

            query = query.Provider.CreateQuery(call);
            first = false;
        }

        return source with { Query = query };
    }

    /// <summary>
    /// Applies the OFFSET/FETCH clause of <paramref name="orderByClause"/> to <paramref name="query"/>.
    /// The clause paginates the final result, so it must be applied after the projection and DISTINCT.
    /// </summary>
    private static IQueryable ApplyOffsetFetch(IQueryable query, SqlOrderByClause orderByClause, IReadOnlyDictionary<string, TdsQueryParameter> parameters)
    {
        if (orderByClause.OffsetFetchClause is null)
        {
            return query;
        }

        var offset = ReadNonNegativeInt(orderByClause.OffsetFetchClause.Offset, parameters, "OFFSET");
        var skipCall = Expression.Call(
            typeof(Queryable),
            nameof(Queryable.Skip),
            [query.ElementType],
            query.Expression,
            Expression.Constant(offset));
        query = query.Provider.CreateQuery(skipCall);

        if (orderByClause.OffsetFetchClause.Fetch is not null)
        {
            var fetch = ReadNonNegativeInt(orderByClause.OffsetFetchClause.Fetch, parameters, "FETCH");
            var takeCall = Expression.Call(
                typeof(Queryable),
                nameof(Queryable.Take),
                [query.ElementType],
                query.Expression,
                Expression.Constant(fetch));
            query = query.Provider.CreateQuery(takeCall);
        }

        return query;
    }

    private static QuerySource CreateProjectionSource(IQueryable query)
    {
        return new QuerySource(
            query,
            query.ElementType,
            new Dictionary<string, AliasBinding>(StringComparer.OrdinalIgnoreCase)
            {
                ["result"] = new AliasBinding(query.ElementType, expression => expression),
            });
    }

    private static IQueryable ApplyTop(IQueryable query, SqlTopSpecification topSpecification, IReadOnlyDictionary<string, TdsQueryParameter> parameters)
    {
        if (topSpecification.IsPercent || topSpecification.IsWithTies)
        {
            throw new TdsQueryEngineException("TOP PERCENT and TOP WITH TIES are not supported.");
        }

        var count = ReadNonNegativeInt(topSpecification.Value, parameters, "TOP");
        var call = Expression.Call(
            typeof(Queryable),
            nameof(Queryable.Take),
            [query.ElementType],
            query.Expression,
            Expression.Constant(count));

        return query.Provider.CreateQuery(call);
    }

    private static IQueryable ApplyDistinct(IQueryable query)
    {
        var call = Expression.Call(
            typeof(Queryable),
            nameof(Queryable.Distinct),
            [query.ElementType],
            query.Expression);

        return query.Provider.CreateQuery(call);
    }

    private GroupedQuerySource ApplyGroupBy(QuerySource source, SqlGroupByClause groupByClause, IReadOnlyDictionary<string, TdsQueryParameter> parameters, IReadOnlyDictionary<string, TdsQueryRoot> cteRoots, QueryExecutionContext queryExecutionContext)
    {
        if (groupByClause.HasAll || groupByClause.Option != SqlGroupByOptionType.None || groupByClause.Items.Count == 0)
        {
            throw new TdsQueryEngineException("Only simple GROUP BY expressions are supported.");
        }

        var parameter = Expression.Parameter(source.RowType, "row");
        var keyValues = new List<Expression>();
        var keyMembers = new List<TdsProjectionMember>();
        var keys = new List<GroupKey>();
        foreach (var item in groupByClause.Items)
        {
            if (item is not SqlSimpleGroupByItem groupByItem)
            {
                throw new TdsQueryEngineException("Only simple GROUP BY expressions are supported.");
            }

            var keyValue = BuildScalar(groupByItem.Expression, source.Aliases, parameter, parameters, cteRoots, queryExecutionContext);
            var keyName = GetColumnName(groupByItem.Expression);
            var tableAlias = GetTableAlias((SqlScalarRefExpression)groupByItem.Expression, source.Aliases);
            if (keys.Exists(key => key.IsColumn(tableAlias, keyName)))
            {
                throw new TdsQueryEngineException($"Duplicate GROUP BY column '{keyName}'.");
            }

            // Two tables can have a column with the same name, while the members of the key have different names
            var memberName = keyName;
            for (var suffix = 2; keyMembers.Exists(member => string.Equals(member.Name, memberName, StringComparison.OrdinalIgnoreCase)); suffix++)
            {
                memberName = string.Create(CultureInfo.InvariantCulture, $"{keyName}{suffix}");
            }

            keyValues.Add(keyValue);
            keyMembers.Add(new TdsProjectionMember(memberName, keyValue.Type));
            keys.Add(new GroupKey(tableAlias, keyName, new AliasBinding(keyValue.Type, expression => groupByClause.Items.Count == 1 ? expression : Expression.Property(expression, memberName))));
        }

        Expression key;
        Type keyType;
        if (keyValues.Count == 1)
        {
            key = keyValues[0];
            keyType = key.Type;
        }
        else
        {
            keyType = TdsProjectionTypeFactory.GetCarrierType(keyMembers);
            var bindings = keyMembers.Select((member, index) => Expression.Bind(keyType.GetProperty(member.Name)!, keyValues[index])).ToArray();
            key = Expression.MemberInit(Expression.New(keyType), bindings);
        }

        var call = Expression.Call(
            typeof(Queryable),
            nameof(Queryable.GroupBy),
            [source.RowType, keyType],
            source.Query.Expression,
            Expression.Quote(Expression.Lambda(key, parameter)));
        var query = source.Query.Provider.CreateQuery(call);

        return new GroupedQuerySource(
            query,
            query.ElementType,
            source.RowType,
            keys,
            source.Aliases);
    }

    private GroupedQuerySource ApplyHaving(GroupedQuerySource source, SqlBooleanExpression expression, IReadOnlyDictionary<string, TdsQueryParameter> parameters, IReadOnlyDictionary<string, TdsQueryRoot> cteRoots, QueryExecutionContext queryExecutionContext)
    {
        var parameter = Expression.Parameter(source.GroupType, "group");
        var predicate = BuildGroupBoolean(expression, source, parameter, parameters, cteRoots, queryExecutionContext);
        var call = Expression.Call(
            typeof(Queryable),
            nameof(Queryable.Where),
            [source.GroupType],
            source.Query.Expression,
            Expression.Quote(Expression.Lambda(predicate, parameter)));

        return source with { Query = source.Query.Provider.CreateQuery(call) };
    }

    private IQueryable ApplyGroupSelect(GroupedQuerySource source, SqlSelectClause selectClause, IReadOnlyDictionary<string, TdsQueryParameter> parameters, IReadOnlyDictionary<string, TdsQueryRoot> cteRoots, QueryExecutionContext queryExecutionContext, PositionalColumnNames? columnNames)
    {
        var projectionNames = GetProjectionNames(selectClause, columnNames, GetGroupColumnName);
        var parameter = Expression.Parameter(source.GroupType, "group");
        var members = new List<TdsProjectionMember>();
        var values = new List<Expression>();
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var selectExpression in selectClause.SelectExpressions)
        {
            if (selectExpression is not SqlSelectScalarExpression scalarExpression)
            {
                throw new TdsQueryEngineException("Only scalar GROUP BY SELECT expressions are supported.");
            }

            var value = BuildGroupScalar(scalarExpression.Expression, source, parameter, parameters, cteRoots, queryExecutionContext);
            var name = projectionNames[values.Count]!;
            if (!names.Add(name))
            {
                throw new TdsQueryEngineException($"Duplicate SELECT column name '{name}'.");
            }

            members.Add(new TdsProjectionMember(name, value.Type));
            values.Add(value);
        }

        var projectionType = TdsProjectionTypeFactory.GetProjectionType(members);
        var bindings = members.Select((member, index) => Expression.Bind(projectionType.GetProperty(member.Name)!, values[index])).ToArray();
        var body = Expression.MemberInit(Expression.New(projectionType), bindings);
        var call = Expression.Call(
            typeof(Queryable),
            nameof(Queryable.Select),
            [source.GroupType, projectionType],
            source.Query.Expression,
            Expression.Quote(Expression.Lambda(body, parameter)));

        return source.Query.Provider.CreateQuery(call);
    }

    private IQueryable ApplySelect(QuerySource source, SqlSelectClause selectClause, IReadOnlyDictionary<string, TdsQueryParameter> parameters, IReadOnlyDictionary<string, TdsQueryRoot> cteRoots, QueryExecutionContext queryExecutionContext, PositionalColumnNames? columnNames = null)
    {
        if (selectClause.SelectExpressions.Count == 1 && selectClause.SelectExpressions[0] is SqlSelectStarExpression)
        {
            if (source.Aliases.Count != 1)
            {
                throw new TdsQueryEngineException("SELECT * is only supported for single-table queries.");
            }

            return source.Query;
        }

        var projectionNames = GetProjectionNames(selectClause, columnNames, GetColumnName);
        var parameter = Expression.Parameter(source.RowType, "row");
        var members = new List<TdsProjectionMember>();
        var values = new List<Expression>();
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var selectExpression in selectClause.SelectExpressions)
        {
            if (selectExpression is not SqlSelectScalarExpression scalarExpression)
            {
                throw new TdsQueryEngineException("Only scalar column SELECT expressions are supported.");
            }

            var value = BuildScalar(scalarExpression.Expression, source.Aliases, parameter, parameters, cteRoots, queryExecutionContext);
            var name = projectionNames[values.Count]!;
            if (!names.Add(name))
            {
                throw new TdsQueryEngineException($"Duplicate SELECT column name '{name}'.");
            }

            members.Add(new TdsProjectionMember(name, value.Type));
            values.Add(value);
        }

        var projectionType = TdsProjectionTypeFactory.GetProjectionType(members);
        var bindings = members.Select((member, index) => Expression.Bind(projectionType.GetProperty(member.Name)!, values[index])).ToArray();
        var body = Expression.MemberInit(Expression.New(projectionType), bindings);
        var call = Expression.Call(
            typeof(Queryable),
            nameof(Queryable.Select),
            [source.RowType, projectionType],
            source.Query.Expression,
            Expression.Quote(Expression.Lambda(body, parameter)));

        return source.Query.Provider.CreateQuery(call);
    }

    /// <summary>Builds a predicate that is true exactly when SQL would evaluate <paramref name="expression"/> to TRUE.</summary>
    /// <param name="negated">When true, builds the predicate for <c>NOT expression</c>.</param>
    /// <remarks>
    /// SQL uses three-valued logic and a WHERE clause keeps a row only when the predicate is TRUE,
    /// so UNKNOWN and FALSE can both be collapsed to <see langword="false"/> here. That collapse is
    /// only valid if NOT never wraps an already-collapsed predicate, because <c>NOT UNKNOWN</c> is
    /// UNKNOWN while <c>!false</c> is <see langword="true"/>. NOT is therefore pushed down into the
    /// leaves instead: De Morgan for AND/OR (which holds in three-valued logic) and operator
    /// negation for comparisons.
    /// </remarks>
    private Expression BuildBoolean(SqlBooleanExpression expression, IReadOnlyDictionary<string, AliasBinding> aliases, ParameterExpression parameter, IReadOnlyDictionary<string, TdsQueryParameter> parameters, IReadOnlyDictionary<string, TdsQueryRoot> cteRoots, QueryExecutionContext queryExecutionContext, bool negated = false)
    {
        while (expression is SqlNotBooleanExpression notExpression)
        {
            expression = notExpression.Expression;
            negated = !negated;
        }

        queryExecutionContext.EnterLevel();
        var result = expression switch
        {
            SqlComparisonBooleanExpression comparison => BuildComparison(comparison, aliases, parameter, parameters, cteRoots, queryExecutionContext, negated),
            SqlInBooleanExpression inExpression => BuildInBoolean(inExpression, aliases, parameter, parameters, cteRoots, queryExecutionContext, negated),
            SqlIsNullBooleanExpression isNullExpression => BuildIsNullBoolean(isNullExpression, aliases, parameter, parameters, cteRoots, queryExecutionContext, negated),
            SqlExistsBooleanExpression existsExpression => BuildExistsBoolean(existsExpression, aliases, parameter, parameters, cteRoots, queryExecutionContext, negated),
            SqlLikeBooleanExpression likeExpression => BuildLikeBoolean(likeExpression, aliases, parameter, parameters, cteRoots, queryExecutionContext, negated),
            SqlBinaryBooleanExpression { Operator: SqlBooleanOperatorType.And or SqlBooleanOperatorType.Or } binary => BuildBinaryBoolean(binary, operand => BuildBoolean(operand, aliases, parameter, parameters, cteRoots, queryExecutionContext, negated), negated),
            _ => throw new TdsQueryEngineException("Only comparison, IN, EXISTS, LIKE, and IS NULL predicates combined with AND/OR/NOT are supported."),
        };
        queryExecutionContext.ExitLevel();
        return result;
    }

    private static Expression BuildBinaryBoolean(SqlBinaryBooleanExpression expression, Func<SqlBooleanExpression, Expression> buildOperand, bool negated = false)
    {
        // The operators are left-associative, so a long condition is a chain of left operands: it is not walked recursively
        var operatorType = expression.Operator;
        var rightOperands = new Stack<SqlBooleanExpression>();
        SqlBooleanExpression left = expression;
        while (left is SqlBinaryBooleanExpression binary && binary.Operator == operatorType)
        {
            rightOperands.Push(binary.Right);
            left = binary.Left;
        }

        var operands = new List<Expression>(rightOperands.Count + 1) { buildOperand(left) };
        while (rightOperands.TryPop(out var right))
        {
            operands.Add(buildOperand(right));
        }

        return CombineBooleans(operands, isAnd: operatorType is SqlBooleanOperatorType.And ^ negated);
    }

    private Expression BuildComparison(SqlComparisonBooleanExpression comparison, IReadOnlyDictionary<string, AliasBinding> aliases, ParameterExpression parameter, IReadOnlyDictionary<string, TdsQueryParameter> parameters, IReadOnlyDictionary<string, TdsQueryRoot> cteRoots, QueryExecutionContext queryExecutionContext, bool negated)
    {
        var left = BuildScalar(comparison.Left, aliases, parameter, parameters, cteRoots, queryExecutionContext);
        var right = BuildScalar(comparison.Right, aliases, parameter, parameters, cteRoots, queryExecutionContext, left.Type);
        UnifyComparisonTypes(ref left, ref right);

        var comparisonOperator = negated ? NegateComparisonOperator(comparison.ComparisonOperator) : comparison.ComparisonOperator;
        return BuildComparisonCore(left, right, comparisonOperator, "Comparison operator");
    }

    private static Expression BuildComparisonCore(Expression left, Expression right, SqlComparisonBooleanExpressionType comparisonOperator, string operatorDescription)
    {
        // Any comparison with NULL is UNKNOWN in SQL, and never TRUE, whichever operator is used.
        if (IsNullConstant(left) || IsNullConstant(right))
        {
            return Expression.Constant(value: false, typeof(bool));
        }

        Func<Expression, Expression, BinaryExpression> factory = comparisonOperator switch
        {
            SqlComparisonBooleanExpressionType.Equals => Expression.Equal,
            SqlComparisonBooleanExpressionType.NotEqual => Expression.NotEqual,
            SqlComparisonBooleanExpressionType.LessOrGreaterThan => Expression.NotEqual,
            SqlComparisonBooleanExpressionType.GreaterThan => Expression.GreaterThan,
            SqlComparisonBooleanExpressionType.GreaterThanOrEqual => Expression.GreaterThanOrEqual,
            SqlComparisonBooleanExpressionType.LessThan => Expression.LessThan,
            SqlComparisonBooleanExpressionType.LessThanOrEqual => Expression.LessThanOrEqual,
            _ => throw new TdsQueryEngineException($"{operatorDescription} '{comparisonOperator}' is not supported."),
        };

        Expression comparison;
        try
        {
            comparison = factory(left, right);
        }
        catch (InvalidOperationException)
        {
            // System.Linq.Expressions reports operand types the operator is not defined for
            throw new TdsQueryEngineException($"{operatorDescription} '{comparisonOperator}' is not supported between values of type '{left.Type.Name}' and '{right.Type.Name}'.");
        }

        // Ordering comparisons on Nullable<T> already yield false for a null operand, which matches
        // SQL. Equality does not: null == null is true in .NET and null != x is true for any x.
        var guardLeft = false;
        var guardRight = false;
        switch (comparisonOperator)
        {
            case SqlComparisonBooleanExpressionType.Equals:
                // Only wrong when both sides are NULL, so guarding one side is enough.
                guardLeft = CanBeNull(left) && CanBeNull(right);
                break;

            case SqlComparisonBooleanExpressionType.NotEqual:
            case SqlComparisonBooleanExpressionType.LessOrGreaterThan:
                guardLeft = CanBeNull(left);
                guardRight = CanBeNull(right);
                break;
        }

        if (guardRight)
        {
            comparison = Expression.AndAlso(BuildIsNotNull(right), comparison);
        }

        if (guardLeft)
        {
            comparison = Expression.AndAlso(BuildIsNotNull(left), comparison);
        }

        return comparison;
    }

    private static void UnifyComparisonTypes(ref Expression left, ref Expression right)
    {
        if (left.Type == right.Type)
        {
            return;
        }

        if (NumericTypes.IsNumeric(left.Type) && NumericTypes.IsNumeric(right.Type))
        {
            // Converting a number to the type of the other one can change its value, e.g. Id = BigId
            var type = NumericTypes.GetCommonType(left.Type, right.Type);
            left = ConvertExpression(left, type);
            right = ConvertExpression(right, type);
            return;
        }

        // Converting a nullable value to its non-nullable type throws on NULL, e.g. Id = Score with an int? Score
        if (IsNullableValueType(right.Type))
        {
            left = ConvertExpression(left, MakeNullableType(left.Type));
        }

        right = ConvertExpression(right, left.Type);
    }

    private static SqlComparisonBooleanExpressionType NegateComparisonOperator(SqlComparisonBooleanExpressionType comparisonOperator)
    {
        return comparisonOperator switch
        {
            SqlComparisonBooleanExpressionType.Equals => SqlComparisonBooleanExpressionType.NotEqual,
            SqlComparisonBooleanExpressionType.NotEqual => SqlComparisonBooleanExpressionType.Equals,
            SqlComparisonBooleanExpressionType.LessOrGreaterThan => SqlComparisonBooleanExpressionType.Equals,
            SqlComparisonBooleanExpressionType.GreaterThan => SqlComparisonBooleanExpressionType.LessThanOrEqual,
            SqlComparisonBooleanExpressionType.GreaterThanOrEqual => SqlComparisonBooleanExpressionType.LessThan,
            SqlComparisonBooleanExpressionType.LessThan => SqlComparisonBooleanExpressionType.GreaterThanOrEqual,
            SqlComparisonBooleanExpressionType.LessThanOrEqual => SqlComparisonBooleanExpressionType.GreaterThan,
            // Unsupported operators are reported by the caller, which names the original operator.
            _ => comparisonOperator,
        };
    }

    /// <summary>Returns whether the expression can evaluate to NULL at run time.</summary>
    /// <remarks>SQL parameters and literals are baked in as constants, so their nullness is known while translating.</remarks>
    private static bool CanBeNull(Expression expression)
    {
        if (expression.Type.IsValueType && Nullable.GetUnderlyingType(expression.Type) is null)
        {
            return false;
        }

        return expression is not ConstantExpression { Value: not null };
    }

    private static bool IsNullConstant(Expression expression)
    {
        return expression is ConstantExpression { Value: null };
    }

    private static Expression BuildIsNotNull(Expression expression)
    {
        return Expression.NotEqual(expression, Expression.Constant(null, expression.Type));
    }

    private Expression BuildInBoolean(SqlInBooleanExpression expression, IReadOnlyDictionary<string, AliasBinding> aliases, ParameterExpression parameter, IReadOnlyDictionary<string, TdsQueryParameter> parameters, IReadOnlyDictionary<string, TdsQueryRoot> cteRoots, QueryExecutionContext queryExecutionContext, bool negated)
    {
        var inExpression = BuildScalar(expression.InExpression, aliases, parameter, parameters, cteRoots, queryExecutionContext);
        var hasNot = expression.HasNot ^ negated;
        return expression.ComparisonValue switch
        {
            SqlInBooleanExpressionCollectionValue collectionValue => BuildInCollectionBoolean(collectionValue, inExpression, aliases, parameter, parameters, cteRoots, queryExecutionContext, hasNot),
            SqlInBooleanExpressionQueryValue queryValue => BuildInSubqueryBoolean(queryValue, inExpression, aliases, parameter, parameters, cteRoots, queryExecutionContext, hasNot),
            _ => throw new TdsQueryEngineException("Only IN collections and simple IN subqueries are supported."),
        };
    }

    private Expression BuildInCollectionBoolean(SqlInBooleanExpressionCollectionValue collectionValue, Expression inExpression, IReadOnlyDictionary<string, AliasBinding> aliases, ParameterExpression parameter, IReadOnlyDictionary<string, TdsQueryParameter> parameters, IReadOnlyDictionary<string, TdsQueryRoot> cteRoots, QueryExecutionContext queryExecutionContext, bool hasNot)
    {
        var values = collectionValue.Values
            .Select(value => BuildScalar(value, aliases, parameter, parameters, cteRoots, queryExecutionContext, inExpression.Type))
            .ToArray();

        // Converting a number to the type of the first one can change its value, e.g. Id IN (BigId, 2.5)
        foreach (var value in values)
        {
            if (NumericTypes.IsNumeric(inExpression.Type) && NumericTypes.IsNumeric(value.Type))
            {
                inExpression = ConvertExpression(inExpression, NumericTypes.GetCommonType(inExpression.Type, value.Type));
            }
        }

        // Converting a nullable value to its non-nullable type throws on NULL, e.g. Date IN (Shipped, '2024-01-01') with a nullable Shipped
        if (Array.Exists(values, value => value.Type != inExpression.Type && IsNullableValueType(value.Type)))
        {
            inExpression = ConvertExpression(inExpression, MakeNullableType(inExpression.Type));
        }

        for (var i = 0; i < values.Length; i++)
        {
            values[i] = EnsureExpressionType(values[i], inExpression.Type);
        }

        var valuesArray = Expression.NewArrayInit(inExpression.Type, values);
        Expression contains = Expression.Call(
            typeof(Enumerable),
            nameof(Enumerable.Contains),
            [inExpression.Type],
            valuesArray,
            inExpression);

        Expression? containsNull = null;
        if (hasNot && Array.Exists(values, CanBeNull))
        {
            containsNull = Expression.Call(
                typeof(Enumerable),
                nameof(Enumerable.Contains),
                [inExpression.Type],
                valuesArray,
                Expression.Constant(null, inExpression.Type));
        }

        return BuildInResult(contains, containsNull, inExpression, hasNot);
    }

    private Expression BuildInSubqueryBoolean(SqlInBooleanExpressionQueryValue queryValue, Expression inExpression, IReadOnlyDictionary<string, AliasBinding> aliases, ParameterExpression parameter, IReadOnlyDictionary<string, TdsQueryParameter> parameters, IReadOnlyDictionary<string, TdsQueryRoot> cteRoots, QueryExecutionContext queryExecutionContext, bool hasNot)
    {
        var subquery = TranslateInSubquery(queryValue.Value, inExpression.Type, aliases, parameter, parameters, cteRoots, queryExecutionContext);
        inExpression = EnsureExpressionType(inExpression, subquery.ElementType);
        Expression contains = Expression.Call(
            typeof(Queryable),
            nameof(Queryable.Contains),
            [inExpression.Type],
            subquery.Expression,
            inExpression);

        Expression? containsNull = null;
        Expression? isEmpty = null;
        if (hasNot && !(inExpression.Type.IsValueType && Nullable.GetUnderlyingType(inExpression.Type) is null))
        {
            isEmpty = Expression.Not(Expression.Call(typeof(Queryable), nameof(Queryable.Any), [subquery.ElementType], subquery.Expression));
            containsNull = Expression.Call(
                typeof(Queryable),
                nameof(Queryable.Contains),
                [inExpression.Type],
                subquery.Expression,
                Expression.Constant(null, inExpression.Type));
        }

        return BuildInResult(contains, containsNull, inExpression, hasNot, isEmpty);
    }

    /// <param name="contains">Whether the values contain the expression.</param>
    /// <param name="containsNull">Whether the values contain NULL, or <see langword="null"/> when they cannot, or when it does not matter.</param>
    /// <param name="inExpression">The expression to find in the values.</param>
    /// <param name="hasNot">Whether the operator is NOT IN.</param>
    /// <param name="isEmpty">Whether there is no value, or <see langword="null"/> when there is at least one.</param>
    /// <remarks>
    /// <c>x IN (...)</c> is TRUE only when x is not NULL and matches a non-NULL element: a NULL in
    /// the list makes a non-match UNKNOWN rather than FALSE, which excludes the row either way.
    /// <c>x NOT IN (...)</c> additionally becomes UNKNOWN whenever the list contains a NULL, so no
    /// row qualifies at all. It is TRUE for every row, even when x is NULL, when there is no value.
    /// </remarks>
    private static Expression BuildInResult(Expression contains, Expression? containsNull, Expression inExpression, bool hasNot, Expression? isEmpty = null)
    {
        var result = hasNot ? Expression.Not(contains) : contains;
        if (containsNull is not null)
        {
            result = Expression.AndAlso(Expression.Not(containsNull), result);
        }

        if (CanBeNull(inExpression))
        {
            result = isEmpty is not null
                ? Expression.Condition(BuildIsNotNull(inExpression), result, isEmpty)
                : Expression.AndAlso(BuildIsNotNull(inExpression), result);
        }

        return result;
    }

    private Expression BuildExistsBoolean(SqlExistsBooleanExpression expression, IReadOnlyDictionary<string, AliasBinding> aliases, ParameterExpression parameter, IReadOnlyDictionary<string, TdsQueryParameter> parameters, IReadOnlyDictionary<string, TdsQueryRoot> cteRoots, QueryExecutionContext queryExecutionContext, bool negated)
    {
        var subquery = TranslateExistsSubquery(expression.QueryExpression, aliases, parameter, parameters, cteRoots, queryExecutionContext);
        Expression any = Expression.Call(
            typeof(Queryable),
            nameof(Queryable.Any),
            [subquery.ElementType],
            subquery.Expression);

        // EXISTS is never UNKNOWN, so it can be negated directly.
        return negated ? Expression.Not(any) : any;
    }

    /// <remarks>
    /// <c>x LIKE p</c> and <c>x NOT LIKE p</c> are UNKNOWN when x, p or the escape character is NULL. A constant pattern
    /// made of literal text with an optional <c>%</c> at its ends is translated to <c>==</c>, <c>StartsWith</c>,
    /// <c>EndsWith</c> or <c>Contains</c>, which LINQ providers usually support. Other patterns call
    /// <see cref="SqlLikePattern.Like(string?, string?, string?)"/>.
    /// </remarks>
    private Expression BuildLikeBoolean(SqlLikeBooleanExpression expression, IReadOnlyDictionary<string, AliasBinding> aliases, ParameterExpression parameter, IReadOnlyDictionary<string, TdsQueryParameter> parameters, IReadOnlyDictionary<string, TdsQueryRoot> cteRoots, QueryExecutionContext queryExecutionContext, bool negated)
    {
        var value = BuildScalar(expression.Expression, aliases, parameter, parameters, cteRoots, queryExecutionContext);
        var pattern = BuildScalar(expression.LikePattern, aliases, parameter, parameters, cteRoots, queryExecutionContext, typeof(string));
        var escape = expression.EscapeClause is null
            ? null
            : BuildScalar(expression.EscapeClause, aliases, parameter, parameters, cteRoots, queryExecutionContext, typeof(string));
        if (IsNullConstant(value) || IsNullConstant(pattern) || (escape is not null && IsNullConstant(escape)))
        {
            return Expression.Constant(value: false, typeof(bool));
        }

        // SQL Server converts a value of another type to text, e.g. Id LIKE '4%'
        value = SqlFunctions.EnsureString(value);
        pattern = SqlFunctions.EnsureString(pattern);
        escape = escape is null ? null : SqlFunctions.EnsureString(escape);

        var hasNot = expression.HasNot ^ negated;
        if (pattern is ConstantExpression { Value: string patternText } && escape is null or ConstantExpression)
        {
            var escapeCharacter = SqlLikePattern.GetEscapeCharacter((string?)((ConstantExpression?)escape)?.Value);
            SqlLikePattern.ValidatePattern(patternText);
            if (SqlLikePattern.TryGetSimplePattern(patternText, escapeCharacter, out var kind, out var text))
            {
                var textExpression = Expression.Constant(text, typeof(string));
                var ordinal = Expression.Constant(StringComparison.Ordinal);
                Expression match = kind switch
                {
                    SqlLikePattern.SimplePatternKind.Equals => Expression.Equal(value, textExpression),
                    SqlLikePattern.SimplePatternKind.StartsWith => Expression.Call(value, typeof(string).GetMethod(nameof(string.StartsWith), [typeof(string), typeof(StringComparison)])!, textExpression, ordinal),
                    SqlLikePattern.SimplePatternKind.EndsWith => Expression.Call(value, typeof(string).GetMethod(nameof(string.EndsWith), [typeof(string), typeof(StringComparison)])!, textExpression, ordinal),
                    _ => Expression.Call(value, typeof(string).GetMethod(nameof(string.Contains), [typeof(string)])!, textExpression),
                };

                if (hasNot)
                {
                    match = Expression.Not(match);
                }

                return CanBeNull(value) ? Expression.AndAlso(BuildIsNotNull(value), match) : match;
            }
        }

        var call = Expression.Call(
            typeof(SqlLikePattern).GetMethod(nameof(SqlLikePattern.Like))!,
            value,
            pattern,
            escape ?? Expression.Constant(null, typeof(string)));
        return Expression.Equal(call, Expression.Constant(!hasNot, typeof(bool?)));
    }

    private Expression BuildIsNullBoolean(SqlIsNullBooleanExpression expression, IReadOnlyDictionary<string, AliasBinding> aliases, ParameterExpression parameter, IReadOnlyDictionary<string, TdsQueryParameter> parameters, IReadOnlyDictionary<string, TdsQueryRoot> cteRoots, QueryExecutionContext queryExecutionContext, bool negated)
    {
        var value = BuildScalar(expression.Expression, aliases, parameter, parameters, cteRoots, queryExecutionContext);

        // IS NULL is never UNKNOWN, so it can be negated directly.
        var hasNot = expression.HasNot ^ negated;
        if (value.Type.IsValueType && Nullable.GetUnderlyingType(value.Type) is null)
        {
            return Expression.Constant(hasNot, typeof(bool));
        }

        var nullExpression = Expression.Constant(null, value.Type);
        var isNullExpression = Expression.Equal(value, nullExpression);
        return hasNot ? Expression.Not(isNullExpression) : isNullExpression;
    }

    private IQueryable TranslateInSubquery(SqlQueryExpression queryExpression, Type targetType, IReadOnlyDictionary<string, AliasBinding> outerAliases, ParameterExpression outerParameter, IReadOnlyDictionary<string, TdsQueryParameter> parameters, IReadOnlyDictionary<string, TdsQueryRoot> cteRoots, QueryExecutionContext queryExecutionContext)
    {
        if (queryExpression is not SqlQuerySpecification querySpecification)
        {
            throw new TdsQueryEngineException("Only simple query specifications are supported in IN subqueries.");
        }

        if (querySpecification.SelectClause.IsDistinct ||
            querySpecification.SelectClause.Top is not null ||
            querySpecification.IntoClause is not null ||
            querySpecification.WindowClause is not null ||
            querySpecification.ForClause is not null ||
            querySpecification.GroupByClause is not null ||
            querySpecification.HavingClause is not null ||
            querySpecification.OrderByClause is not null)
        {
            throw new TdsQueryEngineException("The IN subquery uses a SELECT feature that is not supported.");
        }

        if (querySpecification.SelectClause.SelectExpressions.Count != 1 ||
            querySpecification.SelectClause.SelectExpressions[0] is not SqlSelectScalarExpression selectExpression)
        {
            throw new TdsQueryEngineException("The IN subquery must select exactly one scalar expression.");
        }

        var source = BuildSource(querySpecification.FromClause, cteRoots, parameters, queryExecutionContext);
        var parameter = Expression.Parameter(source.RowType, GetUniqueParameterName(GetTypeParameterName(source.RowType), outerParameter.Name));
        var scopedAliases = CreateScopedAliases(source.Aliases, outerAliases, outerParameter);
        if (querySpecification.WhereClause?.Expression is not null)
        {
            var predicate = BuildBoolean(querySpecification.WhereClause.Expression, scopedAliases, parameter, parameters, cteRoots, queryExecutionContext);
            var whereCall = Expression.Call(
                typeof(Queryable),
                nameof(Queryable.Where),
                [source.RowType],
                source.Query.Expression,
                Expression.Quote(Expression.Lambda(predicate, parameter)));

            source = source with { Query = source.Query.Provider.CreateQuery(whereCall) };
        }

        // Converting a nullable value to its non-nullable type throws on NULL: the subquery then returns nullable values,
        // e.g. Id IN (SELECT Stock FROM products) with an int? Stock
        var value = BuildScalar(selectExpression.Expression, scopedAliases, parameter, parameters, cteRoots, queryExecutionContext, targetType);
        var elementType = value.Type switch
        {
            _ when NumericTypes.IsNumeric(value.Type) && NumericTypes.IsNumeric(targetType) => NumericTypes.GetCommonType(targetType, value.Type),
            _ when value.Type != targetType && IsNullableValueType(value.Type) => MakeNullableType(targetType),
            _ => targetType,
        };
        value = EnsureExpressionType(value, elementType);

        var call = Expression.Call(
            typeof(Queryable),
            nameof(Queryable.Select),
            [source.RowType, elementType],
            source.Query.Expression,
            Expression.Quote(Expression.Lambda(value, parameter)));

        return source.Query.Provider.CreateQuery(call);
    }

    /// <summary>Translates a subquery used as a value, e.g. <c>(SELECT MAX(Amount) FROM orders o WHERE o.Id = c.Id)</c>.</summary>
    /// <remarks>
    /// The subquery is NULL when it returns no row. An aggregate always returns one row. Other subqueries call
    /// <see cref="ScalarSubqueryCore{T}(IEnumerable{T})"/>, which reports the error 512 of SQL Server when there are
    /// several rows.
    /// </remarks>
    private Expression BuildScalarSubquery(SqlQueryExpression queryExpression, IReadOnlyDictionary<string, AliasBinding> outerAliases, ParameterExpression outerParameter, IReadOnlyDictionary<string, TdsQueryParameter> parameters, IReadOnlyDictionary<string, TdsQueryRoot> cteRoots, QueryExecutionContext queryExecutionContext, Type? targetType)
    {
        if (queryExpression is not SqlQuerySpecification querySpecification)
        {
            throw new TdsQueryEngineException("Only simple query specifications are supported in scalar subqueries.");
        }

        if (querySpecification.SelectClause.IsDistinct ||
            querySpecification.IntoClause is not null ||
            querySpecification.WindowClause is not null ||
            querySpecification.ForClause is not null ||
            querySpecification.GroupByClause is not null ||
            querySpecification.HavingClause is not null)
        {
            throw new TdsQueryEngineException("The scalar subquery uses a SELECT feature that is not supported.");
        }

        if (querySpecification.SelectClause.SelectExpressions.Count != 1 ||
            querySpecification.SelectClause.SelectExpressions[0] is not SqlSelectScalarExpression selectExpression)
        {
            throw new TdsQueryEngineException("Only one expression can be specified in the select list when the subquery is not introduced with EXISTS.", errorNumber: 116);
        }

        var source = BuildSource(querySpecification.FromClause, cteRoots, parameters, queryExecutionContext);
        source = source with { Aliases = CreateScopedAliases(source.Aliases, outerAliases, outerParameter) };
        if (querySpecification.WhereClause?.Expression is not null)
        {
            source = ApplyWhere(source, querySpecification.WhereClause.Expression, parameters, cteRoots, queryExecutionContext);
        }

        Expression result;
        if (selectExpression.Expression is SqlAggregateFunctionCallExpression aggregateFunction)
        {
            if (querySpecification.SelectClause.Top is not null || querySpecification.OrderByClause is not null)
            {
                throw new TdsQueryEngineException("The scalar subquery uses a SELECT feature that is not supported.");
            }

            result = BuildSubqueryAggregate(aggregateFunction, source, parameters, cteRoots, queryExecutionContext);
        }
        else
        {
            if (querySpecification.OrderByClause is not null)
            {
                if (querySpecification.SelectClause.Top is null)
                {
                    throw new TdsQueryEngineException("The ORDER BY clause is invalid in subqueries unless TOP is also specified.", errorNumber: 1033);
                }

                source = ApplyOrderBy(source, querySpecification.OrderByClause, parameters, cteRoots, queryExecutionContext);
            }

            var rowParameter = Expression.Parameter(source.RowType, GetUniqueParameterName(GetTypeParameterName(source.RowType), outerParameter.Name));
            var value = BuildScalar(selectExpression.Expression, source.Aliases, rowParameter, parameters, cteRoots, queryExecutionContext);

            // An empty subquery is NULL, so the value must be able to hold NULL
            var valueType = MakeNullableType(value.Type);
            value = EnsureExpressionType(value, valueType);
            var call = Expression.Call(
                typeof(Queryable),
                nameof(Queryable.Select),
                [source.RowType, valueType],
                source.Query.Expression,
                Expression.Quote(Expression.Lambda(value, rowParameter)));
            var query = source.Query.Provider.CreateQuery(call);
            if (querySpecification.SelectClause.Top is not null)
            {
                query = ApplyTop(query, querySpecification.SelectClause.Top, parameters);
            }

            result = Expression.Call(
                typeof(TdsQueryEngineExecutor).GetMethod(nameof(ScalarSubqueryCore), BindingFlags.NonPublic | BindingFlags.Static)!.MakeGenericMethod(valueType),
                query.Expression);
        }

        return targetType is null ? result : ConvertToTargetType(result, MakeNullableType(targetType));
    }

    private Expression BuildSubqueryAggregate(SqlAggregateFunctionCallExpression aggregateFunction, QuerySource source, IReadOnlyDictionary<string, TdsQueryParameter> parameters, IReadOnlyDictionary<string, TdsQueryRoot> cteRoots, QueryExecutionContext queryExecutionContext)
    {
        var functionName = aggregateFunction.FunctionName.ToUpperInvariant();
        if (functionName == "COUNT")
        {
            if (!aggregateFunction.IsStar || aggregateFunction.ArgCount != 0)
            {
                throw new TdsQueryEngineException("Only COUNT(*) aggregate is supported.");
            }

            return Expression.Call(typeof(Queryable), nameof(Queryable.Count), [source.RowType], source.Query.Expression);
        }

        var methodName = functionName switch
        {
            "SUM" => nameof(Queryable.Sum),
            "MIN" => nameof(Queryable.Min),
            "MAX" => nameof(Queryable.Max),
            "AVG" => nameof(Queryable.Average),
            _ => throw new TdsQueryEngineException($"Aggregate function '{aggregateFunction.FunctionName}' is not supported."),
        };

        if (aggregateFunction.IsStar || aggregateFunction.ArgCount != 1 || aggregateFunction.Arguments.SingleOrDefault() is not SqlScalarExpression argumentExpression)
        {
            throw new TdsQueryEngineException($"Aggregate function '{aggregateFunction.FunctionName}' requires exactly one column argument.");
        }

        // The aggregates of SQL are NULL over no row, so the selector is nullable: Min and Max then return null
        // instead of throwing, and Average returns null instead of throwing
        var rowParameter = Expression.Parameter(source.RowType, "row");
        var selectorBody = BuildScalar(argumentExpression, source.Aliases, rowParameter, parameters, cteRoots, queryExecutionContext);
        var selectorType = MakeNullableType(selectorBody.Type);
        var selector = Expression.Quote(Expression.Lambda(EnsureExpressionType(selectorBody, selectorType), rowParameter));
        if (methodName is nameof(Queryable.Min) or nameof(Queryable.Max))
        {
            return Expression.Call(typeof(Queryable), methodName, [source.RowType, selectorType], source.Query.Expression, selector);
        }

        var aggregate = Expression.Call(ResolveQueryableAggregateMethod(methodName, source.RowType, selectorType), source.Query.Expression, selector);
        if (methodName != nameof(Queryable.Sum))
        {
            return aggregate;
        }

        // Sum returns 0 when there is no row, or when all the values are NULL
        var any = CanBeNull(selectorBody)
            ? Expression.Call(typeof(Queryable), nameof(Queryable.Any), [source.RowType], source.Query.Expression, Expression.Quote(Expression.Lambda(BuildIsNotNull(selectorBody), rowParameter)))
            : Expression.Call(typeof(Queryable), nameof(Queryable.Any), [source.RowType], source.Query.Expression);
        return Expression.Condition(
            any,
            aggregate,
            Expression.Constant(null, aggregate.Type));
    }

    private static MethodInfo ResolveQueryableAggregateMethod(string methodName, Type sourceType, Type selectorType)
    {
        var selectorParameterType = typeof(Expression<>).MakeGenericType(typeof(Func<,>).MakeGenericType(sourceType, selectorType));
        foreach (var method in typeof(Queryable).GetMethods(BindingFlags.Public | BindingFlags.Static))
        {
            if (!string.Equals(method.Name, methodName, StringComparison.Ordinal) || !method.IsGenericMethodDefinition || method.GetGenericArguments().Length != 1 || method.GetParameters().Length != 2)
            {
                continue;
            }

            var closedMethod = method.MakeGenericMethod(sourceType);
            if (closedMethod.GetParameters()[1].ParameterType == selectorParameterType)
            {
                return closedMethod;
            }
        }

        throw new TdsQueryEngineException($"Aggregate function '{methodName}' does not support values of type '{GetNonNullableType(selectorType).Name}'.");
    }

    private static T? ScalarSubqueryCore<T>(IEnumerable<T> values)
    {
        using var enumerator = values.GetEnumerator();
        if (!enumerator.MoveNext())
        {
            return default;
        }

        var value = enumerator.Current;
        if (enumerator.MoveNext())
        {
            throw new TdsQueryEngineException("Subquery returned more than 1 value. This is not permitted when the subquery follows =, !=, <, <= , >, >= or when the subquery is used as an expression.", errorNumber: 512);
        }

        return value;
    }

    private IQueryable TranslateExistsSubquery(SqlQueryExpression queryExpression, IReadOnlyDictionary<string, AliasBinding> outerAliases, ParameterExpression outerParameter, IReadOnlyDictionary<string, TdsQueryParameter> parameters, IReadOnlyDictionary<string, TdsQueryRoot> cteRoots, QueryExecutionContext queryExecutionContext)
    {
        if (queryExpression is not SqlQuerySpecification querySpecification)
        {
            throw new TdsQueryEngineException("Only simple query specifications are supported in EXISTS subqueries.");
        }

        if (querySpecification.IntoClause is not null ||
            querySpecification.WindowClause is not null ||
            querySpecification.ForClause is not null ||
            querySpecification.GroupByClause is not null ||
            querySpecification.HavingClause is not null)
        {
            throw new TdsQueryEngineException("The EXISTS subquery uses a SELECT feature that is not supported.");
        }

        var source = BuildSource(querySpecification.FromClause, cteRoots, parameters, queryExecutionContext);
        var parameter = Expression.Parameter(source.RowType, GetUniqueParameterName(GetTypeParameterName(source.RowType), outerParameter.Name));
        var scopedAliases = CreateScopedAliases(source.Aliases, outerAliases, outerParameter);
        if (querySpecification.WhereClause?.Expression is not null)
        {
            var predicate = BuildBoolean(querySpecification.WhereClause.Expression, scopedAliases, parameter, parameters, cteRoots, queryExecutionContext);
            var whereCall = Expression.Call(
                typeof(Queryable),
                nameof(Queryable.Where),
                [source.RowType],
                source.Query.Expression,
                Expression.Quote(Expression.Lambda(predicate, parameter)));

            source = source with { Query = source.Query.Provider.CreateQuery(whereCall) };
        }

        return source.Query;
    }

    private static IReadOnlyDictionary<string, AliasBinding> CreateScopedAliases(IReadOnlyDictionary<string, AliasBinding> sourceAliases, IReadOnlyDictionary<string, AliasBinding> outerAliases, ParameterExpression outerParameter)
    {
        var aliases = new Dictionary<string, AliasBinding>(sourceAliases, StringComparer.OrdinalIgnoreCase);
        foreach (var (name, binding) in outerAliases)
        {
            if (aliases.ContainsKey(name))
            {
                continue;
            }

            // A column of the outer side of a join in the outer query is NULL for the rows that join did not match
            aliases[name] = new AliasBinding(binding.Type, _ => binding.Access(outerParameter), IsOuter: true, IsNullable: binding.IsNullable);
        }

        return aliases;
    }

    private static string GetTypeParameterName(Type type)
    {
        var name = type.Name;
        var genericMarkerIndex = name.IndexOf('`', StringComparison.Ordinal);
        if (genericMarkerIndex >= 0)
        {
            name = name[..genericMarkerIndex];
        }

        if (name.StartsWith("TdsProjection", StringComparison.Ordinal))
        {
            return "projection";
        }

        if (name.StartsWith("TdsCarrier", StringComparison.Ordinal))
        {
            return "carrier";
        }

        if (string.Equals(name, "IGrouping", StringComparison.Ordinal))
        {
            return "group";
        }

        return name.Length == 0 ? "value" : char.ToLowerInvariant(name[0]) + name[1..];
    }

    private static string GetUniqueParameterName(string baseName, params string?[] usedNames)
    {
        var name = baseName;
        var index = 2;
        while (usedNames.Any(usedName => string.Equals(usedName, name, StringComparison.OrdinalIgnoreCase)))
        {
            name = baseName + index.ToString(CultureInfo.InvariantCulture);
            index++;
        }

        return name;
    }

    private Expression BuildGroupBoolean(SqlBooleanExpression expression, GroupedQuerySource source, ParameterExpression parameter, IReadOnlyDictionary<string, TdsQueryParameter> parameters, IReadOnlyDictionary<string, TdsQueryRoot> cteRoots, QueryExecutionContext queryExecutionContext)
    {
        queryExecutionContext.EnterLevel();
        var result = expression switch
        {
            SqlComparisonBooleanExpression comparison => BuildGroupComparison(comparison, source, parameter, parameters, cteRoots, queryExecutionContext),
            SqlIsNullBooleanExpression isNullExpression => BuildGroupIsNullBoolean(isNullExpression, source, parameter, parameters, cteRoots, queryExecutionContext),
            SqlBinaryBooleanExpression { Operator: SqlBooleanOperatorType.And or SqlBooleanOperatorType.Or } binary => BuildBinaryBoolean(binary, operand => BuildGroupBoolean(operand, source, parameter, parameters, cteRoots, queryExecutionContext)),
            _ => throw new TdsQueryEngineException("Only GROUP BY comparison and IS NULL predicates combined with AND/OR are supported."),
        };
        queryExecutionContext.ExitLevel();
        return result;
    }

    private Expression BuildGroupIsNullBoolean(SqlIsNullBooleanExpression expression, GroupedQuerySource source, ParameterExpression parameter, IReadOnlyDictionary<string, TdsQueryParameter> parameters, IReadOnlyDictionary<string, TdsQueryRoot> cteRoots, QueryExecutionContext queryExecutionContext)
    {
        var value = BuildGroupScalar(expression.Expression, source, parameter, parameters, cteRoots, queryExecutionContext);
        if (value.Type.IsValueType && Nullable.GetUnderlyingType(value.Type) is null)
        {
            return Expression.Constant(expression.HasNot, typeof(bool));
        }

        var nullExpression = Expression.Constant(null, value.Type);
        var isNullExpression = Expression.Equal(value, nullExpression);
        return expression.HasNot ? Expression.Not(isNullExpression) : isNullExpression;
    }

    private Expression BuildGroupComparison(SqlComparisonBooleanExpression comparison, GroupedQuerySource source, ParameterExpression parameter, IReadOnlyDictionary<string, TdsQueryParameter> parameters, IReadOnlyDictionary<string, TdsQueryRoot> cteRoots, QueryExecutionContext queryExecutionContext)
    {
        var left = BuildGroupScalar(comparison.Left, source, parameter, parameters, cteRoots, queryExecutionContext);
        var right = BuildGroupScalar(comparison.Right, source, parameter, parameters, cteRoots, queryExecutionContext, left.Type);
        UnifyComparisonTypes(ref left, ref right);

        return BuildComparisonCore(left, right, comparison.ComparisonOperator, "HAVING comparison operator");
    }

    private Expression BuildGroupScalar(SqlScalarExpression expression, GroupedQuerySource source, ParameterExpression parameter, IReadOnlyDictionary<string, TdsQueryParameter> parameters, IReadOnlyDictionary<string, TdsQueryRoot> cteRoots, QueryExecutionContext queryExecutionContext, Type? targetType = null)
    {
        switch (expression)
        {
            case SqlScalarRefExpression column:
                var columnName = GetColumnName(column);
                var tableAlias = GetTableAlias(column, source.Aliases);
                var key = source.Keys.FirstOrDefault(key => key.IsColumn(tableAlias, columnName))
                    ?? throw new TdsQueryEngineException($"Column '{columnName}' must appear in GROUP BY or be used in an aggregate function.");
                return key.Binding.Access(Expression.Property(parameter, nameof(IGrouping<object, object>.Key)));

            case SqlAggregateFunctionCallExpression aggregateFunction:
                return BuildAggregateFunction(aggregateFunction, source, parameter, parameters, cteRoots, queryExecutionContext);

            case SqlLiteralExpression literal:
                return BuildLiteralExpression(literal, targetType);

            case SqlScalarVariableRefExpression variable:
                if (!parameters.TryGetValue(NormalizeName(variable.VariableName), out var queryParameter))
                {
                    throw new TdsQueryEngineException($"Missing SQL parameter '{variable.VariableName}'.");
                }

                return BuildConstant(queryParameter.Value, targetType);
        }

        throw new TdsQueryEngineException("Only GROUP BY columns, aggregate functions, literals, and SQL parameters are supported in grouped expressions.");
    }

    private Expression BuildAggregateFunction(SqlAggregateFunctionCallExpression aggregateFunction, GroupedQuerySource source, ParameterExpression parameter, IReadOnlyDictionary<string, TdsQueryParameter> parameters, IReadOnlyDictionary<string, TdsQueryRoot> cteRoots, QueryExecutionContext queryExecutionContext)
    {
        if (string.Equals(aggregateFunction.FunctionName, "COUNT", StringComparison.OrdinalIgnoreCase))
        {
            if (!aggregateFunction.IsStar || aggregateFunction.ArgCount != 0)
            {
                throw new TdsQueryEngineException("Only COUNT(*) aggregate is supported.");
            }

            return Expression.Call(
                typeof(Enumerable),
                nameof(Enumerable.Count),
                [source.SourceRowType],
                parameter);
        }

        return aggregateFunction.FunctionName.ToUpperInvariant() switch
        {
            "SUM" => BuildAggregateFunctionWithSelector(aggregateFunction, source, parameter, parameters, cteRoots, queryExecutionContext, nameof(Enumerable.Sum)),
            "MIN" => BuildAggregateFunctionWithSelector(aggregateFunction, source, parameter, parameters, cteRoots, queryExecutionContext, nameof(Enumerable.Min)),
            "MAX" => BuildAggregateFunctionWithSelector(aggregateFunction, source, parameter, parameters, cteRoots, queryExecutionContext, nameof(Enumerable.Max)),
            "AVG" => BuildAggregateFunctionWithSelector(aggregateFunction, source, parameter, parameters, cteRoots, queryExecutionContext, nameof(Enumerable.Average)),
            _ => throw new TdsQueryEngineException($"Aggregate function '{aggregateFunction.FunctionName}' is not supported."),
        };
    }

    private Expression BuildAggregateFunctionWithSelector(SqlAggregateFunctionCallExpression aggregateFunction, GroupedQuerySource source, ParameterExpression parameter, IReadOnlyDictionary<string, TdsQueryParameter> parameters, IReadOnlyDictionary<string, TdsQueryRoot> cteRoots, QueryExecutionContext queryExecutionContext, string methodName)
    {
        if (aggregateFunction.IsStar || aggregateFunction.ArgCount != 1 || aggregateFunction.Arguments.SingleOrDefault() is not SqlScalarExpression argumentExpression)
        {
            throw new TdsQueryEngineException($"Aggregate function '{aggregateFunction.FunctionName}' requires exactly one column argument.");
        }

        var rowParameter = Expression.Parameter(source.SourceRowType, "row");
        var selectorBody = BuildScalar(argumentExpression, source.Aliases, rowParameter, parameters, cteRoots, queryExecutionContext);
        var selector = Expression.Lambda(selectorBody, rowParameter);
        var aggregateMethod = ResolveEnumerableAggregateMethod(methodName, source.SourceRowType, selectorBody.Type);

        var aggregate = Expression.Call(aggregateMethod, parameter, selector);
        if (methodName != nameof(Enumerable.Sum) || !CanBeNull(selectorBody))
        {
            return aggregate;
        }

        // Sum returns 0 when all the values are NULL
        return Expression.Condition(
            Expression.Call(typeof(Enumerable), nameof(Enumerable.Any), [source.SourceRowType], parameter, Expression.Lambda(BuildIsNotNull(selectorBody), rowParameter)),
            aggregate,
            Expression.Constant(null, aggregate.Type));
    }

    private static MethodInfo ResolveEnumerableAggregateMethod(string methodName, Type sourceType, Type selectorType)
    {
        var sourceSequenceType = typeof(IEnumerable<>).MakeGenericType(sourceType);
        var selectorTypeDefinition = typeof(Func<,>).MakeGenericType(sourceType, selectorType);
        var methods = typeof(Enumerable)
            .GetMethods(BindingFlags.Public | BindingFlags.Static)
            .Where(method => string.Equals(method.Name, methodName, StringComparison.Ordinal) && method.IsGenericMethodDefinition && method.GetParameters().Length == 2)
            .OrderBy(method => method.GetGenericArguments().Length);
        foreach (var method in methods)
        {
            MethodInfo closedMethod;
            switch (method.GetGenericArguments().Length)
            {
                case 1:
                    closedMethod = method.MakeGenericMethod(sourceType);
                    break;
                case 2:
                    closedMethod = method.MakeGenericMethod(sourceType, selectorType);
                    break;
                default:
                    continue;
            }

            var parameters = closedMethod.GetParameters();
            if (parameters[0].ParameterType == sourceSequenceType && parameters[1].ParameterType == selectorTypeDefinition)
            {
                return closedMethod;
            }
        }

        throw new TdsQueryEngineException($"Aggregate function '{methodName}' does not support values of type '{selectorType.Name}'.");
    }

    private Expression BuildScalar(SqlScalarExpression expression, IReadOnlyDictionary<string, AliasBinding> aliases, ParameterExpression parameter, IReadOnlyDictionary<string, TdsQueryParameter> parameters, IReadOnlyDictionary<string, TdsQueryRoot> cteRoots, QueryExecutionContext queryExecutionContext, Type? targetType = null)
    {
        queryExecutionContext.EnterLevel();
        if (TryBuildScalar(expression, aliases, parameter, parameters, cteRoots, queryExecutionContext, out var result, targetType))
        {
            queryExecutionContext.ExitLevel();
            return result;
        }

        throw new TdsQueryEngineException("Only column references, literals, SQL parameters, scalar functions, scalar subqueries, and arithmetic expressions are supported in expressions.");
    }

    private bool TryBuildScalar(SqlScalarExpression expression, IReadOnlyDictionary<string, AliasBinding> aliases, ParameterExpression parameter, IReadOnlyDictionary<string, TdsQueryParameter> parameters, IReadOnlyDictionary<string, TdsQueryRoot> cteRoots, QueryExecutionContext queryExecutionContext, out Expression result, Type? targetType = null)
    {
        switch (expression)
        {
            case SqlScalarRefExpression column:
                result = BuildColumn(column, aliases, parameter);
                return true;

            case SqlLiteralExpression literal:
                result = BuildLiteralExpression(literal, targetType);
                return true;

            case SqlBinaryScalarExpression binary:
                result = BuildBinaryScalar(binary, aliases, parameter, parameters, cteRoots, queryExecutionContext, targetType);
                return true;

            case SqlUnaryScalarExpression unary:
                result = BuildUnaryScalar(unary, aliases, parameter, parameters, cteRoots, queryExecutionContext, targetType);
                return true;

            case SqlNullScalarExpression nullFunction:
                result = BuildNullScalarFunction(nullFunction, aliases, parameter, parameters, cteRoots, queryExecutionContext);
                return true;

            case SqlScalarFunctionCallExpression scalarFunction:
                result = BuildScalarFunction(scalarFunction, aliases, parameter, parameters, cteRoots, queryExecutionContext, targetType);
                return true;

            case SqlScalarVariableRefExpression variable:
                if (!parameters.TryGetValue(NormalizeName(variable.VariableName), out var queryParameter))
                {
                    throw new TdsQueryEngineException($"Missing SQL parameter '{variable.VariableName}'.");
                }

                result = BuildConstant(queryParameter.Value, targetType);
                return true;

            case SqlScalarSubQueryExpression subquery:
                result = BuildScalarSubquery(subquery.QueryExpression, aliases, parameter, parameters, cteRoots, queryExecutionContext, targetType);
                return true;

            default:
                result = default!;
                return false;
        }
    }

    private Expression BuildBinaryScalar(SqlBinaryScalarExpression expression, IReadOnlyDictionary<string, AliasBinding> aliases, ParameterExpression parameter, IReadOnlyDictionary<string, TdsQueryParameter> parameters, IReadOnlyDictionary<string, TdsQueryRoot> cteRoots, QueryExecutionContext queryExecutionContext, Type? targetType)
    {
        var left = BuildScalar(expression.Left, aliases, parameter, parameters, cteRoots, queryExecutionContext);
        var right = BuildScalar(expression.Right, aliases, parameter, parameters, cteRoots, queryExecutionContext);
        Expression result = expression.Operator switch
        {
            SqlBinaryScalarOperatorType.Add when IsStringType(left.Type) || IsStringType(right.Type) => BuildStringConcatenation(left, right),
            SqlBinaryScalarOperatorType.DoublePipe => BuildStringConcatenation(left, right),
            SqlBinaryScalarOperatorType.Add => BuildArithmeticBinary(left, right, ExpressionType.Add),
            SqlBinaryScalarOperatorType.Subtract => BuildArithmeticBinary(left, right, ExpressionType.Subtract),
            SqlBinaryScalarOperatorType.Multiply => BuildArithmeticBinary(left, right, ExpressionType.Multiply),
            SqlBinaryScalarOperatorType.Divide => BuildArithmeticBinary(left, right, ExpressionType.Divide),
            SqlBinaryScalarOperatorType.Modulus => BuildArithmeticBinary(left, right, ExpressionType.Modulo),
            _ => throw new TdsQueryEngineException($"Scalar operator '{expression.Operator}' is not supported."),
        };

        if (targetType is not null && result.Type != targetType)
        {
            result = ConvertToTargetType(result, targetType);
        }

        return result;
    }

    /// <summary>
    /// Converts the value of an operator to the type its context expects. A value that can be NULL (a scalar subquery that
    /// returns no row, a nullable column) keeps a nullable type, as a scalar subquery does: converting it to the non-nullable
    /// type would read the value of NULL (fuzz regression: <c>WHERE Id &lt;&gt; +(SELECT ...)</c> with an empty subquery).
    /// The NULL literal of an operand has the type <see cref="object"/>: it becomes a NULL constant of the target type
    /// instead of being unboxed, so the comparisons see a NULL (fuzz regression: <c>WHERE 1 = +NULL</c>).
    /// </summary>
    private static Expression ConvertToTargetType(Expression value, Type targetType)
    {
        if (IsNullConstant(value))
        {
            return Expression.Constant(value: null, MakeNullableType(targetType));
        }

        // The caller converts both operands to a type that can hold the values, e.g. Id = BigId + 1
        if (NumericTypes.IsNarrowing(value.Type, targetType))
        {
            return value;
        }

        return ConvertExpression(value, IsNullableValueType(value.Type) ? MakeNullableType(targetType) : targetType);
    }

    private Expression BuildUnaryScalar(SqlUnaryScalarExpression expression, IReadOnlyDictionary<string, AliasBinding> aliases, ParameterExpression parameter, IReadOnlyDictionary<string, TdsQueryParameter> parameters, IReadOnlyDictionary<string, TdsQueryRoot> cteRoots, QueryExecutionContext queryExecutionContext, Type? targetType)
    {
        var value = BuildScalar(expression.Expression, aliases, parameter, parameters, cteRoots, queryExecutionContext);
        Expression result = expression.Operator switch
        {
            SqlUnaryScalarOperatorType.Positive => value,

            // The negation of NULL is NULL
            SqlUnaryScalarOperatorType.Negative when IsNullConstant(value) => value,
            SqlUnaryScalarOperatorType.Negative when IsNumericType(value.Type) => BuildNegation(value),
            SqlUnaryScalarOperatorType.Negative => throw new TdsQueryEngineException("The unary minus operator requires a numeric operand."),
            _ => throw new TdsQueryEngineException($"Unary scalar operator '{expression.Operator}' is not supported."),
        };

        if (targetType is not null && result.Type != targetType)
        {
            result = ConvertToTargetType(result, targetType);
        }

        return result;
    }

    private Expression BuildScalarFunction(SqlScalarFunctionCallExpression function, IReadOnlyDictionary<string, AliasBinding> aliases, ParameterExpression parameter, IReadOnlyDictionary<string, TdsQueryParameter> parameters, IReadOnlyDictionary<string, TdsQueryRoot> cteRoots, QueryExecutionContext queryExecutionContext, Type? targetType)
    {
        Expression result = function switch
        {
            SqlConvertExpression convert => BuildConvertScalarFunction(convert, aliases, parameter, parameters, cteRoots, queryExecutionContext),
            SqlCastExpression cast => BuildCastScalarFunction(cast, aliases, parameter, parameters, cteRoots, queryExecutionContext),
            SqlBuiltinScalarFunctionCallExpression builtin => BuildBuiltinScalarFunction(builtin, aliases, parameter, parameters, cteRoots, queryExecutionContext),
            SqlUserDefinedScalarFunctionCallExpression userDefined => BuildUserDefinedScalarFunction(userDefined, aliases, parameter, parameters, cteRoots, queryExecutionContext),
            _ => throw new TdsQueryEngineException($"Scalar function '{function.GetType().Name}' is not supported."),
        };

        // Converting a nullable result to a non-nullable type throws on NULL, e.g. TRY_CAST('x' AS datetime)
        if (targetType is not null && result.Type != targetType)
        {
            result = ConvertToTargetType(result, targetType);
        }

        return result;
    }

    private Expression BuildUserDefinedScalarFunction(SqlUserDefinedScalarFunctionCallExpression function, IReadOnlyDictionary<string, AliasBinding> aliases, ParameterExpression parameter, IReadOnlyDictionary<string, TdsQueryParameter> parameters, IReadOnlyDictionary<string, TdsQueryRoot> cteRoots, QueryExecutionContext queryExecutionContext)
    {
        if (!TryGetMethodInvocation(function.ObjectIdentifier, out var receiverParts, out var methodName))
        {
            throw new TdsQueryEngineException($"Scalar function '{function.ObjectIdentifier.Sql}' is not supported.");
        }

        var xmlExpression = BuildColumnByParts(receiverParts, aliases, parameter);
        return methodName.ToUpperInvariant() switch
        {
            "QUERY" => BuildXmlQueryMethod(function, aliases, parameter, parameters, cteRoots, queryExecutionContext, xmlExpression),
            "VALUE" => BuildXmlValueMethod(function, aliases, parameter, parameters, cteRoots, queryExecutionContext, xmlExpression),
            "EXIST" => BuildXmlExistMethod(function, aliases, parameter, parameters, cteRoots, queryExecutionContext, xmlExpression),
            _ => throw new TdsQueryEngineException($"Scalar function '{function.ObjectIdentifier.Sql}' is not supported."),
        };
    }

    private Expression BuildXmlQueryMethod(SqlUserDefinedScalarFunctionCallExpression function, IReadOnlyDictionary<string, AliasBinding> aliases, ParameterExpression parameter, IReadOnlyDictionary<string, TdsQueryParameter> parameters, IReadOnlyDictionary<string, TdsQueryRoot> cteRoots, QueryExecutionContext queryExecutionContext, Expression xmlExpression)
    {
        if (function.Arguments is not { Count: 1 })
        {
            throw new TdsQueryEngineException("xml.query requires exactly one XQuery argument.");
        }

        var xqueryExpression = EnsureXQueryArgument(BuildScalar(function.Arguments[0], aliases, parameter, parameters, cteRoots, queryExecutionContext, targetType: typeof(string)), "xml.query");
        return Expression.Call(
            typeof(TdsQueryEngineExecutor).GetMethod(nameof(XmlQueryCore), BindingFlags.NonPublic | BindingFlags.Static)!,
            Expression.Convert(xmlExpression, typeof(object)),
            xqueryExpression,
            queryExecutionContext.XmlMethodContext.Capture());
    }

    private Expression BuildXmlValueMethod(SqlUserDefinedScalarFunctionCallExpression function, IReadOnlyDictionary<string, AliasBinding> aliases, ParameterExpression parameter, IReadOnlyDictionary<string, TdsQueryParameter> parameters, IReadOnlyDictionary<string, TdsQueryRoot> cteRoots, QueryExecutionContext queryExecutionContext, Expression xmlExpression)
    {
        if (function.Arguments is not { Count: 2 })
        {
            throw new TdsQueryEngineException("xml.value requires an XQuery argument and a SQL type argument.");
        }

        var xqueryExpression = EnsureXQueryArgument(BuildScalar(function.Arguments[0], aliases, parameter, parameters, cteRoots, queryExecutionContext, targetType: typeof(string)), "xml.value");
        if (function.Arguments[1] is not SqlLiteralExpression { Type: LiteralValueType.String or LiteralValueType.UnicodeString } typeLiteral)
        {
            throw new TdsQueryEngineException("xml.value requires a string SQL type literal as second argument.");
        }

        var targetType = ResolveSqlTypeFromText(typeLiteral.Value);
        var call = Expression.Call(
            typeof(TdsQueryEngineExecutor).GetMethod(nameof(XmlValueCore), BindingFlags.NonPublic | BindingFlags.Static)!,
            Expression.Convert(xmlExpression, typeof(object)),
            xqueryExpression,
            Expression.Constant(targetType),
            queryExecutionContext.XmlMethodContext.Capture());

        return Expression.Convert(call, targetType.ClrType);
    }

    private Expression BuildXmlExistMethod(SqlUserDefinedScalarFunctionCallExpression function, IReadOnlyDictionary<string, AliasBinding> aliases, ParameterExpression parameter, IReadOnlyDictionary<string, TdsQueryParameter> parameters, IReadOnlyDictionary<string, TdsQueryRoot> cteRoots, QueryExecutionContext queryExecutionContext, Expression xmlExpression)
    {
        if (function.Arguments is not { Count: 1 })
        {
            throw new TdsQueryEngineException("xml.exist requires exactly one XQuery argument.");
        }

        var xqueryExpression = EnsureXQueryArgument(BuildScalar(function.Arguments[0], aliases, parameter, parameters, cteRoots, queryExecutionContext, targetType: typeof(string)), "xml.exist");
        return Expression.Call(
            typeof(TdsQueryEngineExecutor).GetMethod(nameof(XmlExistCore), BindingFlags.NonPublic | BindingFlags.Static)!,
            Expression.Convert(xmlExpression, typeof(object)),
            xqueryExpression,
            queryExecutionContext.XmlMethodContext.Capture());
    }

    private Expression BuildBuiltinScalarFunction(SqlBuiltinScalarFunctionCallExpression function, IReadOnlyDictionary<string, AliasBinding> aliases, ParameterExpression parameter, IReadOnlyDictionary<string, TdsQueryParameter> parameters, IReadOnlyDictionary<string, TdsQueryRoot> cteRoots, QueryExecutionContext queryExecutionContext)
    {
        if (function.IsStar)
        {
            throw new TdsQueryEngineException($"Scalar function '{function.FunctionName}' does not support '*'.");
        }

        var functionName = function.FunctionName.ToUpperInvariant();
        if (functionName == "DATEADD")
        {
            return BuildDateAddScalarFunction(function, aliases, parameter, parameters, cteRoots, queryExecutionContext);
        }

        if (functionName == "DATEDIFF")
        {
            return BuildDateDiffScalarFunction(function, aliases, parameter, parameters, cteRoots, queryExecutionContext);
        }

        var arguments = function.Arguments?.Select(argument => BuildScalar(argument, aliases, parameter, parameters, cteRoots, queryExecutionContext)).ToArray() ?? [];
        if (!_scalarFunctions.TryGetValue(function.FunctionName, out var mapping))
        {
            throw new TdsQueryEngineException($"Scalar function '{function.FunctionName}' is not supported.");
        }

        return new CancellationTokenVisitor(arguments, SqlFunctions.CancellationTokenPlaceholder, SqlFunctions.CaptureCancellationToken(queryExecutionContext.CancellationToken)).Visit(mapping(arguments));
    }

    /// <summary>
    /// Gives the token of the query to the built-in functions that a scalar function calls. The application can wrap a built-in
    /// mapping in its own, so the calls can be anywhere in the expression. The arguments are already processed.
    /// </summary>
    private sealed class CancellationTokenVisitor(Expression[] arguments, Expression placeholder, Expression cancellationToken) : ExpressionVisitor
    {
        private readonly HashSet<Expression> _arguments = [.. arguments];

        [return: NotNullIfNotNull(nameof(node))]
        public override Expression? Visit(Expression? node)
        {
            if (node == placeholder)
            {
                return cancellationToken;
            }

            return node is null || _arguments.Contains(node) ? node : base.Visit(node);
        }
    }

    private Expression BuildCastScalarFunction(SqlCastExpression function, IReadOnlyDictionary<string, AliasBinding> aliases, ParameterExpression parameter, IReadOnlyDictionary<string, TdsQueryParameter> parameters, IReadOnlyDictionary<string, TdsQueryRoot> cteRoots, QueryExecutionContext queryExecutionContext)
    {
        var functionName = function.FunctionName.ToUpperInvariant();
        if (functionName is not ("CAST" or "TRY_CAST"))
        {
            throw new TdsQueryEngineException($"Scalar function '{function.FunctionName}' is not supported.");
        }

        if (function.IsStar || function.ArgCount != 1 || function.Arguments.SingleOrDefault() is not SqlScalarExpression valueExpression)
        {
            throw new TdsQueryEngineException($"Scalar function '{function.FunctionName}' requires exactly one argument.");
        }

        var value = BuildScalar(valueExpression, aliases, parameter, parameters, cteRoots, queryExecutionContext);
        if (IsXmlDataType(function.DataTypeSpec))
        {
            var useTryConvertForXml = functionName == "TRY_CAST";
            return BuildXmlTypeConversion(value, function.DataTypeSpec, useTryConvertForXml, queryExecutionContext);
        }

        var targetType = GetDataType(function.DataTypeSpec);
        var useTryConvert = functionName == "TRY_CAST";
        return BuildTypeConversion(value, targetType, useTryConvert);
    }

    private Expression BuildConvertScalarFunction(SqlConvertExpression function, IReadOnlyDictionary<string, AliasBinding> aliases, ParameterExpression parameter, IReadOnlyDictionary<string, TdsQueryParameter> parameters, IReadOnlyDictionary<string, TdsQueryRoot> cteRoots, QueryExecutionContext queryExecutionContext)
    {
        if (function.IsStar || function.ArgCount is < 1 or > 2 || function.Arguments.FirstOrDefault() is not SqlScalarExpression valueExpression)
        {
            throw new TdsQueryEngineException($"Scalar function '{function.FunctionName}' requires one value argument and an optional style argument.");
        }

        var value = BuildScalar(valueExpression, aliases, parameter, parameters, cteRoots, queryExecutionContext);
        var useTryConvert = function.FunctionName.StartsWith("TRY_", StringComparison.OrdinalIgnoreCase);
        if (IsXmlDataType(function.DataTypeSpec))
        {
            return BuildXmlTypeConversion(value, function.DataTypeSpec, useTryConvert, queryExecutionContext);
        }

        var targetType = GetDataType(function.DataTypeSpec);
        return BuildTypeConversion(value, targetType, useTryConvert);
    }

    private Expression BuildNullScalarFunction(SqlNullScalarExpression function, IReadOnlyDictionary<string, AliasBinding> aliases, ParameterExpression parameter, IReadOnlyDictionary<string, TdsQueryParameter> parameters, IReadOnlyDictionary<string, TdsQueryRoot> cteRoots, QueryExecutionContext queryExecutionContext)
    {
        // The parser does not model these functions (the node has no children), so the arguments are read from the SQL
        // text of the node. Do not use SqlCodeObject.Xml: its XmlWriter rejects the characters XML does not allow (NUL,
        // unpaired surrogates) and rewrites "--" in the text, while a string literal may contain them.
        if (!TryGetFunctionCallText(function.Sql, out var functionName, out var argumentTexts))
        {
            throw new TdsQueryEngineException("Unsupported NULL/conditional scalar expression.");
        }

        var normalizedName = functionName.ToUpperInvariant();
        return normalizedName switch
        {
            "COALESCE" => BuildCoalesceFunction(argumentTexts, aliases, parameter, parameters, cteRoots, queryExecutionContext),
            "NULLIF" => BuildNullIfFunction(argumentTexts, aliases, parameter, parameters, cteRoots, queryExecutionContext),
            "IIF" => BuildIifFunction(argumentTexts, aliases, parameter, parameters, cteRoots, queryExecutionContext),
            _ => throw new TdsQueryEngineException($"Scalar function '{functionName}' is not supported."),
        };
    }

    private Expression BuildCoalesceFunction(IReadOnlyList<string> argumentTexts, IReadOnlyDictionary<string, AliasBinding> aliases, ParameterExpression parameter, IReadOnlyDictionary<string, TdsQueryParameter> parameters, IReadOnlyDictionary<string, TdsQueryRoot> cteRoots, QueryExecutionContext queryExecutionContext)
    {
        if (argumentTexts.Count == 0)
        {
            throw new TdsQueryEngineException("COALESCE requires at least one argument.");
        }

        var expressions = argumentTexts.Select(argument => BuildScalar(ParseScalarExpression(argument), aliases, parameter, parameters, cteRoots, queryExecutionContext)).ToArray();
        var type = MakeNullableType(NumericTypes.GetCommonType(expressions));
        return expressions.Select(expression => ConvertBranch(expression, type)).Aggregate(Expression.Coalesce);
    }

    private Expression BuildNullIfFunction(IReadOnlyList<string> argumentTexts, IReadOnlyDictionary<string, AliasBinding> aliases, ParameterExpression parameter, IReadOnlyDictionary<string, TdsQueryParameter> parameters, IReadOnlyDictionary<string, TdsQueryRoot> cteRoots, QueryExecutionContext queryExecutionContext)
    {
        if (argumentTexts.Count != 2)
        {
            throw new TdsQueryEngineException("NULLIF requires exactly two arguments.");
        }

        var left = BuildScalar(ParseScalarExpression(argumentTexts[0]), aliases, parameter, parameters, cteRoots, queryExecutionContext);
        var right = BuildScalar(ParseScalarExpression(argumentTexts[1]), aliases, parameter, parameters, cteRoots, queryExecutionContext, left.Type);
        // The result has the type of the first argument, but the comparison may need a larger one
        var nullableLeft = EnsureNullableExpression(left);
        var comparedLeft = nullableLeft;
        var comparedRight = EnsureNullableExpression(right);
        UnifyComparisonTypes(ref comparedLeft, ref comparedRight);
        return Expression.Condition(
            Expression.Equal(comparedLeft, comparedRight),
            Expression.Constant(null, nullableLeft.Type),
            nullableLeft);
    }

    private Expression BuildIifFunction(IReadOnlyList<string> argumentTexts, IReadOnlyDictionary<string, AliasBinding> aliases, ParameterExpression parameter, IReadOnlyDictionary<string, TdsQueryParameter> parameters, IReadOnlyDictionary<string, TdsQueryRoot> cteRoots, QueryExecutionContext queryExecutionContext)
    {
        if (argumentTexts.Count != 3)
        {
            throw new TdsQueryEngineException("IIF requires exactly three arguments.");
        }

        // The condition is re-parsed here, detached from the statement being translated, so the CTE scope and
        // the query execution context of the enclosing statement are forwarded to let it use a subquery.
        var condition = BuildBoolean(
            ParseBooleanExpression(argumentTexts[0]),
            aliases,
            parameter,
            parameters,
            cteRoots,
            queryExecutionContext);
        var ifTrue = BuildScalar(ParseScalarExpression(argumentTexts[1]), aliases, parameter, parameters, cteRoots, queryExecutionContext);
        var ifFalse = BuildScalar(ParseScalarExpression(argumentTexts[2]), aliases, parameter, parameters, cteRoots, queryExecutionContext, IsNullConstant(ifTrue) ? null : ifTrue.Type);
        var type = NumericTypes.GetCommonType(ifTrue, ifFalse);
        return Expression.Condition(condition, ConvertBranch(ifTrue, type), ConvertBranch(ifFalse, type));
    }

    /// <summary>Converts one of the values that a function returns to the type of the result. NULL has this type, whatever its own one.</summary>
    private static Expression ConvertBranch(Expression value, Type type)
    {
        return IsNullConstant(value) ? Expression.Constant(null, type) : ConvertExpression(value, type);
    }

    private Expression BuildDateAddScalarFunction(SqlBuiltinScalarFunctionCallExpression function, IReadOnlyDictionary<string, AliasBinding> aliases, ParameterExpression parameter, IReadOnlyDictionary<string, TdsQueryParameter> parameters, IReadOnlyDictionary<string, TdsQueryRoot> cteRoots, QueryExecutionContext queryExecutionContext)
    {
        if (function.ArgCount != 3)
        {
            throw new TdsQueryEngineException("DATEADD requires exactly three arguments.");
        }

        var datePart = Expression.Constant(ReadDatePartName(function.Arguments[0]), typeof(string));
        // The arguments are nullable, so a NULL literal or parameter makes the result NULL
        var value = BuildScalar(function.Arguments[1], aliases, parameter, parameters, cteRoots, queryExecutionContext, targetType: typeof(int?));
        var dateValue = BuildScalar(function.Arguments[2], aliases, parameter, parameters, cteRoots, queryExecutionContext, targetType: typeof(DateTime?));
        return BuildNullPropagatingCall(
            typeof(TdsQueryEngineExecutor).GetMethod(nameof(DateAddCore), BindingFlags.NonPublic | BindingFlags.Static)!,
            datePart,
            value,
            dateValue);
    }

    private Expression BuildDateDiffScalarFunction(SqlBuiltinScalarFunctionCallExpression function, IReadOnlyDictionary<string, AliasBinding> aliases, ParameterExpression parameter, IReadOnlyDictionary<string, TdsQueryParameter> parameters, IReadOnlyDictionary<string, TdsQueryRoot> cteRoots, QueryExecutionContext queryExecutionContext)
    {
        if (function.ArgCount != 3)
        {
            throw new TdsQueryEngineException("DATEDIFF requires exactly three arguments.");
        }

        var datePart = Expression.Constant(ReadDatePartName(function.Arguments[0]), typeof(string));
        // The arguments are nullable, so a NULL literal or parameter makes the result NULL
        var startDate = BuildScalar(function.Arguments[1], aliases, parameter, parameters, cteRoots, queryExecutionContext, targetType: typeof(DateTime?));
        var endDate = BuildScalar(function.Arguments[2], aliases, parameter, parameters, cteRoots, queryExecutionContext, targetType: typeof(DateTime?));
        return BuildNullPropagatingCall(
            typeof(TdsQueryEngineExecutor).GetMethod(nameof(DateDiffCore), BindingFlags.NonPublic | BindingFlags.Static)!,
            datePart,
            startDate,
            endDate);
    }

    /// <summary>Calls a method whose value-type parameters are not nullable: the result is NULL when a nullable argument is NULL.</summary>
    private static Expression BuildNullPropagatingCall(MethodInfo method, params Expression[] arguments)
    {
        var parameterInfos = method.GetParameters();
        var nullChecks = new List<Expression>();
        var callArguments = new Expression[arguments.Length];
        for (var i = 0; i < arguments.Length; i++)
        {
            var argument = arguments[i];
            if (IsNullableValueType(argument.Type) && !IsNullableValueType(parameterInfos[i].ParameterType))
            {
                // A value converted from its non-nullable type, or a constant, is not NULL: it needs no check
                argument = argument switch
                {
                    UnaryExpression { NodeType: ExpressionType.Convert } conversion when conversion.Operand.Type == Nullable.GetUnderlyingType(argument.Type) => conversion.Operand,
                    ConstantExpression { Value: not null } constant => Expression.Constant(constant.Value, Nullable.GetUnderlyingType(argument.Type)!),
                    _ => argument,
                };

                if (IsNullableValueType(argument.Type))
                {
                    nullChecks.Add(Expression.Equal(argument, Expression.Constant(null, argument.Type)));
                    argument = Expression.Property(argument, nameof(Nullable<>.Value));
                }
            }

            callArguments[i] = EnsureExpressionType(argument, parameterInfos[i].ParameterType);
        }

        Expression call = Expression.Call(method, callArguments);
        if (nullChecks.Count == 0)
        {
            return call;
        }

        var resultType = MakeNullableType(call.Type);
        return Expression.Condition(
            nullChecks.Aggregate(Expression.OrElse),
            Expression.Constant(null, resultType),
            Expression.Convert(call, resultType));
    }

    private static Expression BuildArithmeticBinary(Expression left, Expression right, ExpressionType operation)
    {
        // The NULL literal has the type of the other operand
        left = GiveNumericTypeToNull(left, right);
        right = GiveNumericTypeToNull(right, left);

        var leftType = GetNonNullableType(left.Type);
        var rightType = GetNonNullableType(right.Type);
        if (!IsNumericType(leftType) || !IsNumericType(rightType))
        {
            throw new TdsQueryEngineException("Arithmetic operations require numeric operands.");
        }

        // A NULL operand makes the result NULL: keep the operands nullable so the lifted operator propagates it, instead
        // of unwrapping a null value
        var targetType = NumericTypes.GetPromotionType(leftType, rightType);
        if (leftType != left.Type || rightType != right.Type)
        {
            targetType = typeof(Nullable<>).MakeGenericType(targetType);
        }

        return EngineExpressions.Arithmetic(operation, ConvertExpression(left, targetType), ConvertExpression(right, targetType));

        static Expression GiveNumericTypeToNull(Expression operand, Expression otherOperand)
        {
            if (!IsNullConstant(operand) || IsNumericType(operand.Type))
            {
                return operand;
            }

            return Expression.Constant(null, MakeNullableType(IsNumericType(otherOperand.Type) ? otherOperand.Type : typeof(int)));
        }
    }

    private static Expression BuildNegation(Expression value)
    {
        // The unary minus is not defined for the unsigned types
        var type = GetNonNullableType(value.Type);
        var resultType = type switch
        {
            _ when type == typeof(byte) || type == typeof(sbyte) => typeof(short),
            _ when type == typeof(ushort) => typeof(int),
            _ when type == typeof(uint) => typeof(long),
            _ when type == typeof(ulong) => typeof(decimal),
            _ => type,
        };
        return Expression.NegateChecked(ConvertExpression(value, IsNullableValueType(value.Type) ? MakeNullableType(resultType) : resultType));
    }

    private static Expression BuildStringConcatenation(Expression left, Expression right)
    {
        return EngineExpressions.Concatenate(SqlFunctions.EnsureString(left), SqlFunctions.EnsureString(right));
    }

    private static bool IsStringType(Type type) => GetNonNullableType(type) == typeof(string);

    private static bool IsNumericType(Type type) => NumericTypes.IsNumeric(type);

    private static Type GetNonNullableType(Type type) => Nullable.GetUnderlyingType(type) ?? type;

    private static bool TryGetMethodInvocation(SqlObjectIdentifier objectIdentifier, out IReadOnlyList<string> receiverParts, out string methodName)
    {
        methodName = objectIdentifier.ObjectName.Value;
        var parts = new List<string>(capacity: 3);
        if (!string.IsNullOrEmpty(objectIdentifier.ServerName?.Value))
        {
            parts.Add(objectIdentifier.ServerName.Value);
        }

        if (!string.IsNullOrEmpty(objectIdentifier.DatabaseName?.Value))
        {
            parts.Add(objectIdentifier.DatabaseName.Value);
        }

        if (!string.IsNullOrEmpty(objectIdentifier.SchemaName?.Value))
        {
            parts.Add(objectIdentifier.SchemaName.Value);
        }

        receiverParts = parts;
        return parts.Count > 0 && methodName.Length > 0;
    }

    private static Expression BuildColumnByParts(IReadOnlyList<string> parts, IReadOnlyDictionary<string, AliasBinding> aliases, ParameterExpression parameter)
    {
        return parts.Count switch
        {
            1 => BuildUnqualifiedColumn(parts[0], aliases, parameter),
            2 => BuildQualifiedColumn(parts[0], parts[1], aliases, parameter),
            _ => throw new TdsQueryEngineException($"Invalid xml method target '{string.Join(".", parts)}'."),
        };
    }

    private static Expression BuildUnqualifiedColumn(string columnName, IReadOnlyDictionary<string, AliasBinding> aliases, ParameterExpression parameter)
    {
        var binding = aliases[GetTableAlias(columnName, aliases)];
        var member = FindMember(binding.Type, columnName) ?? throw new TdsQueryEngineException($"Unknown column '{columnName}'.");
        return BuildColumnAccess(binding, member, parameter);
    }

    private static string GetTableAlias(SqlScalarRefExpression column, IReadOnlyDictionary<string, AliasBinding> aliases)
    {
        return GetQualifier(column) ?? GetTableAlias(GetColumnName(column), aliases);
    }

    /// <summary>Finds the table that contains an unqualified column.</summary>
    private static string GetTableAlias(string columnName, IReadOnlyDictionary<string, AliasBinding> aliases)
    {
        if (aliases.Count == 1)
        {
            return aliases.Keys.Single();
        }

        var localAliases = aliases.Where(alias => !alias.Value.IsOuter).ToArray();
        var candidates = localAliases.Length == 0 ? aliases : localAliases.AsEnumerable();
        var matches = candidates.Where(alias => FindMember(alias.Value.Type, columnName) is not null).Take(2).ToArray();
        return matches.Length == 1 ? matches[0].Key : throw new TdsQueryEngineException($"Ambiguous or unknown column '{columnName}'.");
    }

    private static Expression BuildQualifiedColumn(string alias, string columnName, IReadOnlyDictionary<string, AliasBinding> aliases, ParameterExpression parameter)
    {
        if (!aliases.TryGetValue(alias, out var binding))
        {
            throw new TdsQueryEngineException($"Unknown table alias '{alias}'.");
        }

        var member = FindMember(binding.Type, columnName) ?? throw new TdsQueryEngineException($"Unknown column '{columnName}'.");
        return BuildColumnAccess(binding, member, parameter);
    }

    private static Expression BuildColumn(SqlScalarRefExpression column, IReadOnlyDictionary<string, AliasBinding> aliases, ParameterExpression parameter)
    {
        var qualifier = GetQualifier(column);
        var columnName = GetColumnName(column);
        return qualifier is null
            ? BuildUnqualifiedColumn(columnName, aliases, parameter)
            : BuildQualifiedColumn(qualifier, columnName, aliases, parameter);
    }

    private static Expression BuildColumnAccess(AliasBinding binding, MemberInfo member, ParameterExpression parameter)
    {
        var instance = binding.Access(parameter);
        var memberAccess = BuildMemberAccess(instance, member);
        if (!binding.IsNullable || instance.Type.IsValueType)
        {
            return memberAccess;
        }

        var nullCheck = Expression.Equal(instance, Expression.Constant(null, instance.Type));
        if (memberAccess.Type.IsValueType && Nullable.GetUnderlyingType(memberAccess.Type) is null)
        {
            var nullableType = typeof(Nullable<>).MakeGenericType(memberAccess.Type);
            return Expression.Condition(
                nullCheck,
                Expression.Constant(null, nullableType),
                Expression.Convert(memberAccess, nullableType));
        }

        return Expression.Condition(
            nullCheck,
            Expression.Constant(null, memberAccess.Type),
            memberAccess);
    }

    private static MemberInfo? FindMember(Type type, string name)
    {
        return type.GetProperties(BindingFlags.Instance | BindingFlags.Public)
                .FirstOrDefault(property => property.GetIndexParameters().Length == 0 && property.CanRead && string.Equals(property.Name, name, StringComparison.OrdinalIgnoreCase))
            ?? (MemberInfo?)type.GetFields(BindingFlags.Instance | BindingFlags.Public)
                .FirstOrDefault(field => string.Equals(field.Name, name, StringComparison.OrdinalIgnoreCase));
    }

    private static List<MemberInfo> GetReadableMembers(Type type)
    {
        return type.GetProperties(BindingFlags.Instance | BindingFlags.Public)
            .Where(property => property.GetIndexParameters().Length == 0 && property.CanRead)
            .Cast<MemberInfo>()
            .Concat(type.GetFields(BindingFlags.Instance | BindingFlags.Public))
            .ToList();
    }

    private static Type GetMemberType(MemberInfo member)
    {
        return member switch
        {
            PropertyInfo property => property.PropertyType,
            FieldInfo field => field.FieldType,
            _ => throw new TdsQueryEngineException($"Unsupported member '{member.Name}'."),
        };
    }

    private static Expression BuildMemberAccess(Expression expression, MemberInfo member)
    {
        return member switch
        {
            PropertyInfo property => Expression.Property(expression, property),
            FieldInfo field => Expression.Field(expression, field),
            _ => throw new TdsQueryEngineException($"Unsupported member '{member.Name}'."),
        };
    }

    private static Expression EnsureXQueryArgument(Expression expression, string methodName)
    {
        // A column keeps its own type whatever the target type, e.g. Id.exist(Score)
        if (expression.Type != typeof(string))
        {
            throw new TdsQueryEngineException($"{methodName} requires a string XQuery argument.");
        }

        return expression;
    }

    private static bool ReferencesAliases(SqlScalarExpression expression, IReadOnlyDictionary<string, AliasBinding> aliases)
    {
        if (expression is not SqlScalarRefExpression column)
        {
            return false;
        }

        var qualifier = GetQualifier(column);
        if (qualifier is not null)
        {
            return aliases.ContainsKey(qualifier);
        }

        var columnName = GetColumnName(column);
        return aliases.Values.Count(alias => FindMember(alias.Type, columnName) is not null) == 1;
    }

    private static Expression ConvertExpression(Expression expression, Type targetType)
    {
        if (expression.Type == targetType)
        {
            return expression;
        }

        try
        {
            return NumericTypes.IsNarrowing(expression.Type, targetType) ? Expression.ConvertChecked(expression, targetType) : Expression.Convert(expression, targetType);
        }
        catch (InvalidOperationException)
        {
            // No coercion operator is defined between the types, e.g. comparing a datetime to an int
            throw new TdsQueryEngineException($"Cannot implicitly convert a value of type '{GetNonNullableType(expression.Type).Name}' to '{GetNonNullableType(targetType).Name}'.");
        }
    }

    private static Expression EnsureNullableExpression(Expression expression)
    {
        if (!expression.Type.IsValueType || Nullable.GetUnderlyingType(expression.Type) is not null)
        {
            return expression;
        }

        var nullableType = typeof(Nullable<>).MakeGenericType(expression.Type);
        return Expression.Convert(expression, nullableType);
    }

    private static Expression EnsureExpressionType(Expression expression, Type targetType)
    {
        return expression.Type == targetType ? expression : ConvertExpression(expression, targetType);
    }

    private Expression BuildXmlTypeConversion(Expression value, SqlDataTypeSpecification dataTypeSpec, bool useTryConvert, QueryExecutionContext queryExecutionContext)
    {
        var schemaCollectionName = dataTypeSpec.XmlSchemaCollection is null
            ? null
            : NormalizeObjectIdentifier(dataTypeSpec.XmlSchemaCollection.Sql);
        XmlSchemaSet? schemaSet = null;
        if (schemaCollectionName is not null && !_xmlSchemaCollections.TryGetValue(schemaCollectionName, out schemaSet))
        {
            throw new TdsQueryEngineException($"Unknown XML schema collection '{schemaCollectionName}'.");
        }

        var method = typeof(TdsQueryEngineExecutor).GetMethod(
            useTryConvert ? nameof(TryConvertToXmlCore) : nameof(ConvertToXmlCore),
            BindingFlags.NonPublic | BindingFlags.Static)!;
        return Expression.Call(
            method,
            Expression.Convert(value, typeof(object)),
            Expression.Constant(schemaCollectionName, typeof(string)),
            Expression.Constant(schemaSet, typeof(XmlSchemaSet)),
            Expression.Constant(dataTypeSpec.XmlDocumentConstraint),
            queryExecutionContext.XmlMethodContext.Capture());
    }

    private static bool IsXmlDataType(SqlDataTypeSpecification dataTypeSpec)
    {
        return string.Equals(dataTypeSpec.DataType.ObjectIdentifier.ObjectName.Value, "XML", StringComparison.OrdinalIgnoreCase);
    }

    private static Expression BuildTypeConversion(Expression value, SqlDataType targetType, bool useTryConvert)
    {
        var method = typeof(TdsQueryEngineExecutor).GetMethod(
            useTryConvert ? nameof(TryConvertToTypeCore) : nameof(ConvertToTypeCore),
            BindingFlags.NonPublic | BindingFlags.Static)!;
        var converted = Expression.Call(
            method,
            Expression.Convert(value, typeof(object)),
            Expression.Constant(targetType));
        return Expression.Convert(converted, useTryConvert || CanBeNull(value) ? MakeNullableType(targetType.ClrType) : targetType.ClrType);
    }

    private static object? ConvertToTypeCore(object? value, SqlDataType targetType)
    {
        return value is null or DBNull ? null : targetType.ApplySize(ConvertValue(value, targetType.ClrType)!, value);
    }

    private static object? TryConvertToTypeCore(object? value, SqlDataType targetType)
    {
        try
        {
            return ConvertToTypeCore(value, targetType);
        }
        catch
        {
            return null;
        }
    }

    private static SqlXmlValue? ConvertToXmlCore(object? value, string? schemaCollectionName, XmlSchemaSet? schemaSet, SqlXmlDocumentConstraint documentConstraint, XmlMethodContext context)
    {
        if (value is null or DBNull)
        {
            return null;
        }

        // The validation adds the default values of the schema to the document
        if (!TryConvertToSqlXmlValue(value, schemaCollectionName, schemaSet is null ? context.GetDocument : context.ParseDocument, out var xmlValue, out var document) || xmlValue is null || document is null)
        {
            throw new TdsQueryEngineException($"Cannot convert value of type '{value.GetType().Name}' to 'XML'.");
        }

        // DOCUMENT/CONTENT need no separate check: parsing the value already rejected anything without a
        // single root element, which is what this engine enforces.
        _ = documentConstraint;
        if (schemaSet is not null)
        {
            ValidateXmlAgainstSchema(document, schemaSet, schemaCollectionName);
        }

        return schemaCollectionName is null ? xmlValue : xmlValue with { SchemaCollection = schemaCollectionName };
    }

    private static SqlXmlValue? TryConvertToXmlCore(object? value, string? schemaCollectionName, XmlSchemaSet? schemaSet, SqlXmlDocumentConstraint documentConstraint, XmlMethodContext context)
    {
        try
        {
            return ConvertToXmlCore(value, schemaCollectionName, schemaSet, documentConstraint, context);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return null;
        }
    }

    private static SqlXmlValue? XmlQueryCore(object? value, string xquery, XmlMethodContext context)
    {
        if (!TryConvertToSqlXmlValue(value, schemaCollectionName: null, context.GetDocument, out var xmlValue, out var document) || xmlValue is null || document is null)
        {
            return null;
        }

        var navigator = CreateXmlContextNavigator(document, context.CancellationToken);
        var evaluation = EvaluateXPath(navigator, xquery);
        if (evaluation is XPathNodeIterator iterator)
        {
            return new SqlXmlValue(string.Concat(context.GetXml(iterator, xmlValue.Value.Length)), xmlValue.SchemaCollection);
        }

        var scalar = Convert.ToString(evaluation, CultureInfo.InvariantCulture) ?? string.Empty;
        return new SqlXmlValue(SecurityElement.Escape(scalar) ?? string.Empty, xmlValue.SchemaCollection);
    }

    private static object XmlValueCore(object? value, string xquery, SqlDataType targetType, XmlMethodContext context)
    {
        if (!TryConvertToSqlXmlValue(value, schemaCollectionName: null, context.GetDocument, out var xmlValue, out var document) || xmlValue is null || document is null)
        {
            throw new TdsQueryEngineException("xml.value cannot be evaluated on NULL.");
        }

        var navigator = CreateXmlContextNavigator(document, context.CancellationToken);
        var evaluation = EvaluateXPath(navigator, xquery);
        if (evaluation is XPathNodeIterator iterator)
        {
            if (!iterator.MoveNext())
            {
                throw new TdsQueryEngineException("xml.value returned an empty sequence.");
            }

            var current = iterator.Current
                ?? throw new TdsQueryEngineException("xml.value returned an invalid sequence.");
            var rawNodeValue = current.Value;
            if (targetType.ClrType == typeof(SqlXmlValue))
            {
                return new SqlXmlValue(XmlMethodContext.GetXml(current), xmlValue.SchemaCollection);
            }

            return ConvertToTypeCore(rawNodeValue, targetType)
                ?? throw new TdsQueryEngineException($"xml.value returned NULL for target type '{targetType.ClrType.Name}'.");
        }

        if (targetType.ClrType == typeof(SqlXmlValue))
        {
            var scalar = Convert.ToString(evaluation, CultureInfo.InvariantCulture) ?? string.Empty;
            return new SqlXmlValue(SecurityElement.Escape(scalar) ?? string.Empty, xmlValue.SchemaCollection);
        }

        return ConvertToTypeCore(evaluation, targetType)
            ?? throw new TdsQueryEngineException($"xml.value returned NULL for target type '{targetType.ClrType.Name}'.");
    }

    private static int? XmlExistCore(object? value, string xquery, XmlMethodContext context)
    {
        if (!TryConvertToSqlXmlValue(value, schemaCollectionName: null, context.GetDocument, out var xmlValue, out var document) || xmlValue is null || document is null)
        {
            return null;
        }

        var navigator = CreateXmlContextNavigator(document, context.CancellationToken);
        var evaluation = EvaluateXPath(navigator, xquery);
        if (evaluation is XPathNodeIterator iterator)
        {
            return iterator.MoveNext() ? 1 : 0;
        }

        return evaluation switch
        {
            bool boolResult => boolResult ? 1 : 0,
            string textResult => string.IsNullOrEmpty(textResult) ? 0 : 1,
            _ => evaluation is null ? 0 : 1,
        };
    }

    private static IEnumerable<SqlXmlValue> XmlNodesCore(object? value, string xquery, XmlMethodContext context)
    {
        if (!TryConvertToSqlXmlValue(value, schemaCollectionName: null, context.GetDocument, out var xmlValue, out var document) || xmlValue is null || document is null)
        {
            return [];
        }

        var navigator = CreateXmlContextNavigator(document, context.CancellationToken);
        var evaluation = EvaluateXPath(navigator, xquery);
        if (evaluation is not XPathNodeIterator iterator)
        {
            return [];
        }

        return [.. context.GetXml(iterator, xmlValue.Value.Length).Select(xml => new SqlXmlValue(xml, xmlValue.SchemaCollection))];
    }

    private static bool TryConvertToSqlXmlValue(object? value, string? schemaCollectionName, Func<string, XDocument> parse, out SqlXmlValue? xmlValue, out XDocument? document)
    {
        document = null;
        if (value is null or DBNull)
        {
            xmlValue = null;
            return true;
        }

        xmlValue = value switch
        {
            SqlXmlValue typedXml => schemaCollectionName is null ? typedXml : typedXml with { SchemaCollection = schemaCollectionName },
            string text => new SqlXmlValue(text, schemaCollectionName),
            XDocument xmlDocument => new SqlXmlValue(xmlDocument.ToString(SaveOptions.DisableFormatting), schemaCollectionName),
            XElement element => new SqlXmlValue(element.ToString(SaveOptions.DisableFormatting), schemaCollectionName),
            XmlDocument xmlDocument => new SqlXmlValue(xmlDocument.OuterXml, schemaCollectionName),
            _ => null,
        };

        if (xmlValue is null)
        {
            return false;
        }

        document = parse(xmlValue.Value);
        return true;
    }

    private static void ValidateXmlAgainstSchema(XDocument document, XmlSchemaSet schemaSet, string? schemaCollectionName)
    {
        string? validationError = null;
        document.Validate(schemaSet, (_, args) =>
        {
            validationError ??= args.Message;
        });

        if (validationError is not null)
        {
            throw new TdsQueryEngineException($"XML value is not valid for schema collection '{schemaCollectionName}': {validationError}");
        }
    }

    /// <summary>Evaluates the argument of an XML method.</summary>
    /// <remarks>
    /// SQL Server's <c>.query()</c>, <c>.value()</c>, <c>.exist()</c> and <c>.nodes()</c> take XQuery; this
    /// engine evaluates XPath 1.0, which covers the common path expressions but not FLWOR, <c>sql:variable()</c>
    /// or the XQuery-only functions. Report what is unsupported rather than letting XPathException escape as a
    /// generic handler failure.
    /// </remarks>
    private static object EvaluateXPath(XPathNavigator navigator, string xquery)
    {
        try
        {
            return navigator.Evaluate(xquery);
        }
        catch (XPathException ex)
        {
            throw new TdsQueryEngineException($"The XML method expression '{xquery}' is not a supported XPath 1.0 expression: {ex.Message}");
        }
    }

    private static CancelableXPathNavigator CreateXmlContextNavigator(XDocument document, CancellationToken cancellationToken)
    {
        var navigator = document.Root?.CreateNavigator()
            ?? throw new TdsQueryEngineException("Cannot evaluate XML query on an empty document.");
        return new CancelableXPathNavigator(navigator, cancellationToken);
    }

    private static SqlDataType GetDataType(SqlDataTypeSpecification dataTypeSpec)
    {
        return SqlDataType.Create(dataTypeSpec.DataType.ObjectIdentifier.ObjectName.Value, dataTypeSpec.Argument1, dataTypeSpec.Argument2, dataTypeSpec.IsMaximum);
    }

    private static bool TryGetFunctionCallText(string? sql, out string functionName, out IReadOnlyList<string> argumentTexts)
    {
        functionName = string.Empty;
        argumentTexts = [];
        var invocation = sql?.Trim();
        if (string.IsNullOrEmpty(invocation))
        {
            return false;
        }

        var startIndex = invocation.IndexOf('(', StringComparison.Ordinal);
        var endIndex = invocation.LastIndexOf(')', StringComparison.Ordinal);
        if (startIndex <= 0 || endIndex <= startIndex)
        {
            return false;
        }

        functionName = invocation[..startIndex].Trim();
        argumentTexts = SplitTopLevelArguments(invocation[(startIndex + 1)..endIndex]);
        return !string.IsNullOrWhiteSpace(functionName);
    }

    private static IReadOnlyList<string> SplitTopLevelArguments(string argumentsText)
    {
        var result = new List<string>();
        var start = 0;
        var depth = 0;
        var inString = false;
        for (var index = 0; index < argumentsText.Length; index++)
        {
            var current = argumentsText[index];
            if (current == '\'')
            {
                if (inString && index + 1 < argumentsText.Length && argumentsText[index + 1] == '\'')
                {
                    index++;
                    continue;
                }

                inString = !inString;
                continue;
            }

            if (inString)
            {
                continue;
            }

            if (current == '(')
            {
                depth++;
            }
            else if (current == ')')
            {
                depth--;
            }
            else if (current == ',' && depth == 0)
            {
                result.Add(argumentsText[start..index].Trim());
                start = index + 1;
            }
        }

        result.Add(argumentsText[start..].Trim());
        return result;
    }

    private static SqlScalarExpression ParseScalarExpression(string expressionText)
    {
        var parseResult = ParseSql("SELECT " + expressionText);
        if (parseResult.Errors.Any() || parseResult.ParseErrors.Any())
        {
            throw new TdsQueryEngineException($"Invalid scalar expression '{expressionText}'.");
        }

        if (parseResult.Script.Batches.Count != 1 ||
            parseResult.Script.Batches[0].Statements.Count != 1 ||
            parseResult.Script.Batches[0].Statements[0] is not SqlSelectStatement selectStatement ||
            selectStatement.SelectSpecification.QueryExpression is not SqlQuerySpecification querySpecification ||
            querySpecification.SelectClause.SelectExpressions.Count != 1 ||
            querySpecification.SelectClause.SelectExpressions[0] is not SqlSelectScalarExpression selectExpression)
        {
            throw new TdsQueryEngineException($"Invalid scalar expression '{expressionText}'.");
        }

        return selectExpression.Expression;
    }

    private static SqlBooleanExpression ParseBooleanExpression(string expressionText)
    {
        var parseResult = ParseSql("SELECT 1 WHERE " + expressionText);
        if (parseResult.Errors.Any() || parseResult.ParseErrors.Any())
        {
            throw new TdsQueryEngineException($"Invalid boolean expression '{expressionText}'.");
        }

        if (parseResult.Script.Batches.Count != 1 ||
            parseResult.Script.Batches[0].Statements.Count != 1 ||
            parseResult.Script.Batches[0].Statements[0] is not SqlSelectStatement selectStatement ||
            selectStatement.SelectSpecification.QueryExpression is not SqlQuerySpecification querySpecification ||
            querySpecification.WhereClause?.Expression is not SqlBooleanExpression expression)
        {
            throw new TdsQueryEngineException($"Invalid boolean expression '{expressionText}'.");
        }

        return expression;
    }

    private static string ReadDatePartName(SqlScalarExpression expression)
    {
        return expression switch
        {
            SqlLiteralExpression literal when literal.Type is LiteralValueType.String or LiteralValueType.UnicodeString or LiteralValueType.Identifier => literal.Value,
            SqlColumnRefExpression column => column.ColumnName.Value,
            _ => throw new TdsQueryEngineException("DATEADD and DATEDIFF require a date part identifier as first argument."),
        };
    }

    private static DateTime DateAddCore(string datePart, int value, DateTime dateValue)
    {
        try
        {
            return datePart.ToUpperInvariant() switch
            {
                "YEAR" or "YY" or "YYYY" => dateValue.AddYears(value),
                "QUARTER" or "QQ" or "Q" => dateValue.AddMonths(checked(value * 3)),
                "MONTH" or "MM" or "M" => dateValue.AddMonths(value),
                "DAYOFYEAR" or "DY" or "Y" or "DAY" or "DD" or "D" => dateValue.AddDays(value),
                "WEEK" or "WK" or "WW" => dateValue.AddDays(value * 7d),
                "HOUR" or "HH" => dateValue.AddHours(value),
                "MINUTE" or "MI" or "N" => dateValue.AddMinutes(value),
                "SECOND" or "SS" or "S" => dateValue.AddSeconds(value),
                "MILLISECOND" or "MS" => dateValue.AddMilliseconds(value),
                _ => throw new TdsQueryEngineException($"DATEADD date part '{datePart}' is not supported."),
            };
        }
        catch (Exception ex) when (ex is ArgumentOutOfRangeException or OverflowException)
        {
            // The result is outside the range of DateTime. 517 is what SQL Server reports.
            throw new TdsQueryEngineException("Adding a value to a 'datetime' column caused an overflow.", errorNumber: 517);
        }
    }

    /// <summary>Counts the boundaries of a date part between two dates, e.g. one day from 23:59 to 00:01 the next day.</summary>
    private static int DateDiffCore(string datePart, DateTime startDate, DateTime endDate)
    {
        var difference = datePart.ToUpperInvariant() switch
        {
            "YEAR" or "YY" or "YYYY" => endDate.Year - startDate.Year,
            "QUARTER" or "QQ" or "Q" => GetQuarter(endDate) - GetQuarter(startDate),
            "MONTH" or "MM" or "M" => (endDate.Year - startDate.Year) * 12 + endDate.Month - startDate.Month,
            "DAYOFYEAR" or "DY" or "Y" or "DAY" or "DD" or "D" => CountBoundaries(TimeSpan.TicksPerDay),

            // A week starts on Sunday, and the first day of DateTime is a Monday
            "WEEK" or "WK" or "WW" => CountBoundaries(TimeSpan.TicksPerDay * 7, offset: TimeSpan.TicksPerDay),
            "HOUR" or "HH" => CountBoundaries(TimeSpan.TicksPerHour),
            "MINUTE" or "MI" or "N" => CountBoundaries(TimeSpan.TicksPerMinute),
            "SECOND" or "SS" or "S" => CountBoundaries(TimeSpan.TicksPerSecond),
            "MILLISECOND" or "MS" => CountBoundaries(TimeSpan.TicksPerMillisecond),
            _ => throw new TdsQueryEngineException($"DATEDIFF date part '{datePart}' is not supported."),
        };

        return difference is >= int.MinValue and <= int.MaxValue
            ? (int)difference
            : throw new TdsQueryEngineException("The datediff function resulted in an overflow. The number of dateparts separating two date/time instances is too large. Try to use datediff with a less precise datepart.", errorNumber: 535);

        static int GetQuarter(DateTime date) => (date.Year * 4) + ((date.Month - 1) / 3);

        long CountBoundaries(long ticks, long offset = 0) => ((endDate.Ticks + offset) / ticks) - ((startDate.Ticks + offset) / ticks);
    }

    private static SqlDataType ResolveSqlTypeFromText(string sqlTypeText)
    {
        var parseResult = ParseSql("SELECT CAST(NULL AS " + sqlTypeText + ")");
        if (parseResult.Errors.Any() || parseResult.ParseErrors.Any())
        {
            throw new TdsQueryEngineException($"xml.value SQL type '{sqlTypeText}' is invalid.");
        }

        if (parseResult.Script.Batches.Count != 1 ||
            parseResult.Script.Batches[0].Statements.Count != 1 ||
            parseResult.Script.Batches[0].Statements[0] is not SqlSelectStatement selectStatement ||
            selectStatement.SelectSpecification.QueryExpression is not SqlQuerySpecification querySpecification ||
            querySpecification.SelectClause.SelectExpressions.Count != 1 ||
            querySpecification.SelectClause.SelectExpressions[0] is not SqlSelectScalarExpression { Expression: SqlCastExpression castExpression })
        {
            throw new TdsQueryEngineException($"xml.value SQL type '{sqlTypeText}' is invalid.");
        }

        return GetDataType(castExpression.DataTypeSpec);
    }

    private static string NormalizeObjectIdentifier(string identifier)
    {
        var parts = identifier.Split('.', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (parts.Length == 0)
        {
            return identifier.Trim();
        }

        return string.Join(".", parts.Select(static part =>
        {
            if (part.Length >= 2 && part[0] == '[' && part[^1] == ']')
            {
                return part[1..^1];
            }

            if (part.Length >= 2 && part[0] == '"' && part[^1] == '"')
            {
                return part[1..^1];
            }

            return part;
        }));
    }

    private static object? ConvertLiteral(SqlLiteralExpression literal, Type? targetType)
    {
        object? value = literal.Type switch
        {
            LiteralValueType.Null => null,
            LiteralValueType.Integer => ConvertIntegerLiteral(literal),
            LiteralValueType.Numeric or LiteralValueType.Money => decimal.TryParse(literal.Value, NumberStyles.Number, CultureInfo.InvariantCulture, out var decimalValue) ? decimalValue : throw InvalidNumericLiteral(literal),
            LiteralValueType.Real => double.TryParse(literal.Value, NumberStyles.Float, CultureInfo.InvariantCulture, out var doubleValue) ? doubleValue : throw InvalidNumericLiteral(literal),
            LiteralValueType.String or LiteralValueType.UnicodeString or LiteralValueType.Identifier => literal.Value,
            _ => throw new TdsQueryEngineException($"Literal type '{literal.Type}' is not supported."),
        };

        return targetType is null ? value : ConvertValue(value, targetType);
    }

    private static Expression BuildLiteralExpression(SqlLiteralExpression literal, Type? targetType)
    {
        return BuildConstant(ConvertLiteral(literal, targetType: null), targetType);
    }

    /// <summary>Builds the constant of a literal or a parameter.</summary>
    /// <param name="value">The value.</param>
    /// <param name="targetType">
    /// The type that the context expects. The constant has another type when this one cannot hold the value: NULL has a nullable
    /// type, and a number that is not an integer, or is too large, keeps its own type.
    /// </param>
    private static Expression BuildConstant(object? value, Type? targetType)
    {
        if (value is null or DBNull)
        {
            return Expression.Constant(null, MakeNullableType(targetType ?? typeof(object)));
        }

        if (targetType is null || SqlValueConverter.IsLossyIntegerConversion(value, GetNonNullableType(targetType)))
        {
            return Expression.Constant(value, value.GetType());
        }

        return Expression.Constant(ConvertValue(value, targetType), targetType);
    }

    private static int ReadNonNegativeInt(SqlScalarExpression expression, IReadOnlyDictionary<string, TdsQueryParameter> parameters, string clauseName)
    {
        object? value = expression switch
        {
            SqlLiteralExpression literal => ConvertLiteral(literal, typeof(int)),
            SqlScalarVariableRefExpression variable when parameters.TryGetValue(NormalizeName(variable.VariableName), out var parameter) => ConvertValue(parameter.Value, typeof(int)),
            SqlScalarVariableRefExpression variable => throw new TdsQueryEngineException($"Missing SQL parameter '{variable.VariableName}'."),
            _ => throw new TdsQueryEngineException($"{clauseName} requires an integer literal or SQL parameter."),
        };
        var count = value is null ? throw new TdsQueryEngineException($"{clauseName} value cannot be NULL.") : (int)value;
        if (count < 0)
        {
            throw new TdsQueryEngineException($"{clauseName} value cannot be negative.");
        }

        return count;
    }

    private static TdsQueryEngineException InvalidNumericLiteral(SqlLiteralExpression literal)
    {
        // The parser accepts tokens such as "$" (money) or "1e" (float) that do not hold a number
        return new TdsQueryEngineException($"Invalid numeric literal '{literal.Value}'.");
    }

    private static object ConvertIntegerLiteral(SqlLiteralExpression literal)
    {
        var value = literal.Value;
        if (int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var intValue))
        {
            return intValue;
        }

        if (long.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var longValue))
        {
            return longValue;
        }

        // SQL Server types an integer literal beyond bigint as numeric
        return decimal.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var decimalValue) ? decimalValue : throw InvalidNumericLiteral(literal);
    }

    private static object? ConvertValue(object? value, Type targetType)
    {
        if (value is DBNull)
        {
            value = null;
        }

        if (value is null)
        {
            if (targetType.IsValueType && Nullable.GetUnderlyingType(targetType) is null)
            {
                throw new TdsQueryEngineException($"Cannot convert NULL to '{targetType.Name}'.");
            }

            return null;
        }

        var nullableType = Nullable.GetUnderlyingType(targetType);
        if (nullableType is not null)
        {
            targetType = nullableType;
        }

        if (targetType.IsInstanceOfType(value))
        {
            return value;
        }

        if (targetType == typeof(SqlXmlValue))
        {
            if (!TryConvertToSqlXmlValue(value, schemaCollectionName: null, static xml => XmlMethodContext.ParseDocument(xml, CancellationToken.None), out var sqlXmlValue, out _) || sqlXmlValue is null)
            {
                throw new TdsQueryEngineException($"Cannot convert value of type '{value.GetType().Name}' to 'XML'.");
            }

            return sqlXmlValue;
        }

        if (value is SqlXmlValue xmlValue)
        {
            if (targetType == typeof(string))
            {
                return xmlValue.Value;
            }

            value = xmlValue.Value;
        }

        try
        {
            return ConvertNonNullValue(value, targetType);
        }
        catch (Exception ex) when (ex is FormatException or InvalidCastException or OverflowException or ArgumentException)
        {
            // The value comes from a literal, a parameter, or a row (CAST, CONVERT), so it is the query that is invalid. The
            // message does not contain the value, as the client may not be allowed to read the row.
            throw new TdsQueryEngineException($"Conversion failed when converting a value of type '{value.GetType().Name}' to data type '{targetType.Name}'.", innerException: ex);
        }
    }

    private static object ConvertNonNullValue(object value, Type targetType)
    {
        if (targetType.IsEnum)
        {
            return value is string text ? Enum.Parse(targetType, text, ignoreCase: true) : Enum.ToObject(targetType, value);
        }

        return SqlValueConverter.ChangeType(value, targetType);
    }

    private static string GetCommandText(TdsQueryContext context)
    {
        if (context.RequestType == TdsQueryRequestType.SqlBatch)
        {
            return string.IsNullOrWhiteSpace(context.CommandText) ? throw new TdsQueryEngineException("The SQL batch is empty.") : context.CommandText;
        }

        var statement = context.Parameters.Count == 0 ? null : context.Parameters[0].AsString();
        return string.IsNullOrWhiteSpace(statement) ? throw new TdsQueryEngineException("sp_executesql did not provide a SQL statement.") : statement;
    }

    private static Dictionary<string, TdsQueryParameter> GetSqlParameters(TdsQueryContext context)
    {
        var result = new Dictionary<string, TdsQueryParameter>(StringComparer.OrdinalIgnoreCase);
        var skip = context.RequestType == TdsQueryRequestType.Rpc ? 2 : 0;
        foreach (var parameter in context.Parameters.Skip(skip))
        {
            result[NormalizeName(parameter.Name)] = parameter;
        }

        return result;
    }

    private static string NormalizeName(string? name)
    {
        return name?.TrimStart('@') ?? string.Empty;
    }

    private static string? GetQualifier(SqlScalarRefExpression column)
    {
        return column.MultipartIdentifier.Count > 1 ? column.MultipartIdentifier[0].Value : null;
    }

    private static string GetColumnName(SqlScalarExpression expression)
    {
        return expression is SqlScalarRefExpression column ? GetColumnName(column) : throw new TdsQueryEngineException("SELECT expression must have an alias.");
    }

    private static string GetGroupColumnName(SqlScalarExpression expression)
    {
        return expression switch
        {
            SqlScalarRefExpression column => GetColumnName(column),
            SqlAggregateFunctionCallExpression aggregateFunction => aggregateFunction.FunctionName,
            _ => throw new TdsQueryEngineException("GROUP BY SELECT expression must have an alias."),
        };
    }

    private static string GetColumnName(SqlScalarRefExpression column)
    {
        return column is SqlColumnRefExpression columnRef ? columnRef.ColumnName.Value : column.MultipartIdentifier[column.MultipartIdentifier.Count - 1].Value;
    }

    [RequiresUnreferencedCode(TdsQueryEngine.RequiresUnreferencedCodeMessage)]
    [RequiresDynamicCode(TdsQueryEngine.RequiresDynamicCodeMessage)]
    private sealed class ParameterNameVisitor : ExpressionVisitor
    {
        private Dictionary<ParameterExpression, ParameterExpression> _scope = [];
        private readonly Dictionary<string, int> _nameCounters = new(StringComparer.OrdinalIgnoreCase);

        protected override Expression VisitLambda<T>(Expression<T> node)
        {
            var previousScope = _scope;
            _scope = new Dictionary<ParameterExpression, ParameterExpression>(previousScope);

            var renamedParameters = new ParameterExpression[node.Parameters.Count];
            for (var i = 0; i < node.Parameters.Count; i++)
            {
                var parameter = node.Parameters[i];
                var renamedParameter = CreateRenamedParameter(parameter.Type);
                _scope[parameter] = renamedParameter;
                renamedParameters[i] = renamedParameter;
            }

            var body = Visit(node.Body);
            _scope = previousScope;
            return Expression.Lambda(body, node.Name, node.TailCall, renamedParameters);
        }

        protected override Expression VisitParameter(ParameterExpression node)
        {
            return _scope.TryGetValue(node, out var renamedParameter) ? renamedParameter : node;
        }

        private ParameterExpression CreateRenamedParameter(Type parameterType)
        {
            var baseName = GetTypeParameterName(parameterType);
            var nextIndex = _nameCounters.TryGetValue(baseName, out var currentIndex) ? currentIndex + 1 : 1;
            _nameCounters[baseName] = nextIndex;
            var parameterName = nextIndex == 1 ? baseName : baseName + nextIndex.ToString(CultureInfo.InvariantCulture);
            return Expression.Parameter(parameterType, parameterName);
        }
    }

    private sealed record QuerySource(IQueryable Query, Type RowType, IReadOnlyDictionary<string, AliasBinding> Aliases);

    /// <summary>Gets the names of the columns of a projection. Expressions that are not scalar get no name, as the projection rejects them.</summary>
    private static string?[] GetProjectionNames(SqlSelectClause selectClause, PositionalColumnNames? columnNames, Func<SqlScalarExpression, string> getDefaultName)
    {
        var expressions = selectClause.SelectExpressions.Select(expression => expression as SqlSelectScalarExpression).ToArray();
        if (columnNames is null)
        {
            return [.. expressions.Select(expression => expression is null ? null : expression.Alias?.Value ?? getDefaultName(expression.Expression))];
        }

        columnNames.EnsureCount(expressions.Length);
        if (columnNames.ReplaceSelectedNames)
        {
            return [.. columnNames.Names];
        }

        // The selected names stay, so ORDER BY can use them. The other columns, and the ones whose name is taken, get
        // the name at their position, made unique: the values are matched to their columns by position.
        var result = new string?[expressions.Length];
        var usedNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        for (var i = 0; i < expressions.Length; i++)
        {
            var selectedName = expressions[i] switch
            {
                { Alias: { } alias } => alias.Value,
                { Expression: SqlScalarRefExpression column } => GetColumnName(column),
                _ => null,
            };
            if (selectedName is not null && usedNames.Add(selectedName))
            {
                result[i] = selectedName;
            }
        }

        for (var i = 0; i < expressions.Length; i++)
        {
            if (result[i] is not null)
            {
                continue;
            }

            var name = columnNames.Names[i];
            for (var suffix = 2; !usedNames.Add(name); suffix++)
            {
                name = string.Create(CultureInfo.InvariantCulture, $"{columnNames.Names[i]}{suffix}");
            }

            result[i] = name;
        }

        return result;
    }

    /// <summary>The names of the selected columns, by position, and the error to report when the number of columns differs.</summary>
    /// <param name="ReplaceSelectedNames">
    /// <see langword="true"/> to replace the names of the selected columns (the recursive members of a common table
    /// expression, named by the anchor), <see langword="false"/> to name only the columns without a name (INSERT ... SELECT).
    /// </param>
    private sealed record PositionalColumnNames(IReadOnlyList<string> Names, Func<int, TdsQueryEngineException> CreateCountMismatchError, bool ReplaceSelectedNames)
    {
        public void EnsureCount(int count)
        {
            if (count != Names.Count)
            {
                throw CreateCountMismatchError(count);
            }
        }
    }

    /// <summary>A translated statement: a query that returns a result set, or a statement that modifies rows and returns their count.</summary>
    private sealed record TranslatedStatement(IQueryable? Query, Func<CancellationToken, ValueTask<long>>? ExecuteAsync);

    private sealed record GroupedQuerySource(IQueryable Query, Type GroupType, Type SourceRowType, IReadOnlyList<GroupKey> Keys, IReadOnlyDictionary<string, AliasBinding> Aliases);

    /// <summary>A column of a GROUP BY clause, and the alias of its table.</summary>
    private sealed record GroupKey(string TableAlias, string ColumnName, AliasBinding Binding)
    {
        public bool IsColumn(string tableAlias, string columnName)
        {
            return string.Equals(TableAlias, tableAlias, StringComparison.OrdinalIgnoreCase) && string.Equals(ColumnName, columnName, StringComparison.OrdinalIgnoreCase);
        }
    }

    private sealed record AliasBinding(Type Type, Func<Expression, Expression> Access, bool IsOuter = false, bool IsNullable = false);
}
