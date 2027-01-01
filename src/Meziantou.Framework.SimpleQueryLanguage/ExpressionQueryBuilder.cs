using System.Linq.Expressions;
using System.Reflection;
using Meziantou.Framework.SimpleQueryLanguage.Binding;
using Meziantou.Framework.SimpleQueryLanguage.Ranges;
using Meziantou.Framework.SimpleQueryLanguage.Syntax;

namespace Meziantou.Framework.SimpleQueryLanguage;

/// <summary>Builds expression-based queries from query strings for use with IQueryable and EF Core.</summary>
/// <typeparam name="T">The type of object to query against.</typeparam>
/// <remarks>
/// Unlike <see cref="QueryBuilder{T}"/> which uses <see cref="Predicate{T}"/> for in-memory evaluation,
/// this builder creates <see cref="Expression{TDelegate}"/> objects that can be translated to SQL by EF Core.
/// </remarks>
/// <example>
/// <code xmlns:ref="urn:meziantou:file-referencer" ref:source="../../tests/Meziantou.Framework.SimpleQueryLanguage.Tests/ExpressionQueryBuilderTests.cs" ref:region="ExpressionQueryBuilder_Build" ref:dedent="true">
/// var queryBuilder = new ExpressionQueryBuilder&lt;Person&gt;();
/// queryBuilder.AddHandler("name", item =&gt; item.FullName);
/// queryBuilder.AddHandler&lt;int&gt;("age", item =&gt; item.Age);
/// var query = queryBuilder.Build("name:John AND age&gt;=21");
///
/// // Apply works on any IQueryable&lt;T&gt;, such as an Entity Framework Core DbSet&lt;T&gt;
/// var people = new[] { new Person("John Doe", 30), new Person("John Smith", 18), new Person("Jane Doe", 25) }.AsQueryable();
/// var results = query.Apply(people).ToList();
/// Assert.Equal("John Doe", Assert.Single(results).FullName);
/// </code>
/// </example>
public sealed class ExpressionQueryBuilder<T>
{
    private static readonly MethodInfo ObjectEqualsMethod = ((Func<object?, object?, bool>)Equals).Method;

    // A handler returns null when it cannot parse the value: the term then matches nothing, with ':' as with '<>'
    private readonly Dictionary<ExpressionFilterKey, Func<string, Expression<Func<T, bool>>?>> _handlers = [];
    private readonly HashSet<string> _keys = [];
    private readonly TimeProvider _timeProvider;
    private readonly TimeZoneInfo _timeZone;
    private FreeTextExpressionHandler<T>? _freeTextHandler;
    private UnhandledPropertyExpressionHandler<T>? _unhandledPropertyHandler;

    /// <summary>Initializes a new instance of <see cref="ExpressionQueryBuilder{T}"/> using the system time provider.</summary>
    public ExpressionQueryBuilder()
        : this(timeProvider: null)
    {
    }

    /// <summary>Initializes a new instance of <see cref="ExpressionQueryBuilder{T}"/> with a specific time provider for date-related range keywords.</summary>
    /// <param name="timeProvider">The time provider to use, or <see langword="null"/> to use <see cref="TimeProvider.System"/>.</param>
    public ExpressionQueryBuilder(TimeProvider? timeProvider)
        : this(timeProvider, timeZone: null)
    {
    }

    /// <summary>Initializes a new instance of <see cref="ExpressionQueryBuilder{T}"/> with a specific time provider and time zone for date-related range keywords.</summary>
    /// <param name="timeProvider">The time provider to use, or <see langword="null"/> to use <see cref="TimeProvider.System"/>.</param>
    /// <param name="timeZone">
    /// The time zone that gives the day boundaries of date keywords, such as <c>today</c> and <c>@today-3d</c>,
    /// or <see langword="null"/> to use <see cref="TimeZoneInfo.Utc"/>.
    /// </param>
    public ExpressionQueryBuilder(TimeProvider? timeProvider, TimeZoneInfo? timeZone)
    {
        _timeProvider = timeProvider ?? TimeProvider.System;
        _timeZone = timeZone ?? TimeZoneInfo.Utc;
    }

    private void AddHandlerCore(string key, KeyValueOperator op, Func<string, Expression<Func<T, bool>>?> handler)
    {
        var lowerKey = key.ToLowerInvariant();
        _handlers.Add(new ExpressionFilterKey(lowerKey, op), handler);
        _keys.Add(lowerKey);
    }

    /// <summary>Gets or sets whether <see cref="Build"/> throws when the query has diagnostics.</summary>
    /// <value>
    /// <see langword="true"/> to throw an <see cref="InvalidQueryException"/> for a query with diagnostics, such as an unbalanced
    /// parenthesis or an unknown key; <see langword="false"/> (the default) to read the query leniently and report the
    /// diagnostics in <see cref="ExpressionQuery{T}.Diagnostics"/>.
    /// </value>
    public bool Strict { get; set; }

    /// <summary>Registers a handler for a string property using a "contains" comparison.</summary>
    /// <param name="key">The property key to handle.</param>
    /// <param name="selector">Expression selecting the string property.</param>
    /// <param name="comparisonType">
    /// The string comparison to use, or <see langword="null"/> to emit a plain <see cref="string.Contains(string)"/> call.
    /// Most LINQ providers, including Entity Framework Core, cannot translate the <see cref="StringComparison"/> overload
    /// of <see cref="string.Contains(string, StringComparison)"/>, so passing a value here makes the query usable in memory only.
    /// When left <see langword="null"/>, case sensitivity is decided by the underlying provider — the database collation for EF Core,
    /// and an ordinal comparison for LINQ to Objects.
    /// </param>
    public void AddHandler(string key, Expression<Func<T, string?>> selector, StringComparison? comparisonType = null)
    {
        AddHandler(key, selector, StringMatchMode.Contains, comparisonType);
    }

    /// <summary>Registers a handler for a string property using the specified match mode.</summary>
    /// <param name="key">The property key to handle.</param>
    /// <param name="selector">Expression selecting the string property.</param>
    /// <param name="matchMode">How the property matches the value of the query.</param>
    /// <param name="comparisonType">
    /// The string comparison to use, or <see langword="null"/> to emit the overload without a <see cref="StringComparison"/>
    /// (or the <c>==</c> operator for <see cref="StringMatchMode.Exact"/>).
    /// Most LINQ providers, including Entity Framework Core, cannot translate the <see cref="StringComparison"/> overloads,
    /// so passing a value here makes the query usable in memory only.
    /// When left <see langword="null"/>, the comparison is decided by the underlying provider — the database collation for EF Core.
    /// For LINQ to Objects, <see cref="StringMatchMode.Contains"/> and <see cref="StringMatchMode.Exact"/> are ordinal, while
    /// <see cref="StringMatchMode.StartsWith"/> and <see cref="StringMatchMode.EndsWith"/> use the current culture, as
    /// <see cref="string.StartsWith(string)"/> and <see cref="string.EndsWith(string)"/> do.
    /// </param>
    public void AddHandler(string key, Expression<Func<T, string?>> selector, StringMatchMode matchMode, StringComparison? comparisonType = null)
    {
        ArgumentNullException.ThrowIfNull(selector);
        if (!Enum.IsDefined(matchMode))
            throw new ArgumentOutOfRangeException(nameof(matchMode), matchMode, message: null);

        // Looked up once rather than for each term of each query
        var method = GetStringMethod(matchMode, comparisonType);

        Expression<Func<T, bool>> CreatePredicate(string value)
        {
            var box = new QueryValueStore<string>(value);
            var valueExpression = Expression.PropertyOrField(Expression.Constant(box), nameof(QueryValueStore<string>.Value));

            Expression body;
            if (method is null)
            {
                body = Expression.Equal(selector.Body, valueExpression);
            }
            else if (comparisonType is null)
            {
                body = Expression.Call(selector.Body, method, valueExpression);
            }
            else
            {
                body = Expression.Call(selector.Body, method, valueExpression, Expression.Constant(comparisonType.Value));
            }

            // The selected property is nullable, so guard the call. EF Core folds this into the generated SQL,
            // and in memory it stops a null property from throwing.
            var notNull = Expression.NotEqual(selector.Body, Expression.Constant(value: null, typeof(string)));

            return Expression.Lambda<Func<T, bool>>(Expression.AndAlso(notNull, body), selector.Parameters);
        }

        AddHandlerCore(key, KeyValueOperator.EqualTo, CreatePredicate);
    }

    /// <summary>Gets the string method that matches a value, or <see langword="null"/> when the <c>==</c> operator compares them.</summary>
    private static MethodInfo? GetStringMethod(StringMatchMode matchMode, StringComparison? comparisonType)
    {
        if (matchMode is StringMatchMode.Exact && comparisonType is null)
            return null;

        var methodName = matchMode switch
        {
            StringMatchMode.Exact => nameof(string.Equals),
            StringMatchMode.StartsWith => nameof(string.StartsWith),
            StringMatchMode.EndsWith => nameof(string.EndsWith),
            _ => nameof(string.Contains),
        };

        return comparisonType is null
            ? typeof(string).GetMethod(methodName, [typeof(string)])
            : typeof(string).GetMethod(methodName, [typeof(string), typeof(StringComparison)]);
    }

    /// <summary>Registers a handler for a property with automatic comparison operators.</summary>
    /// <typeparam name="TValue">The type of the property.</typeparam>
    /// <param name="key">The property key to handle.</param>
    /// <param name="selector">Expression selecting the property.</param>
    /// <param name="tryParseValue">Custom parser for the value, or null to use the default parser.</param>
    public void AddHandler<TValue>(string key, Expression<Func<T, TValue>> selector, ScalarParser<TValue>? tryParseValue = null)
    {
        var parser = RangeSyntax.WithRelativeDates<TValue>(tryParseValue ?? ValueConverter.TryParseValue, _timeProvider, _timeZone);
        // Both bounds of a range are included
        if (SupportsComparison(typeof(TValue), ExpressionType.GreaterThanOrEqual) && SupportsComparison(typeof(TValue), ExpressionType.LessThanOrEqual))
        {
            AddHandlerCore(key, KeyValueOperator.EqualTo, value => CreateRangeExpression(RangeSyntax.TryParse(value, parser, _timeProvider, _timeZone), selector));
        }
        else
        {
            AddHandlerCore(key, KeyValueOperator.EqualTo, value => parser(value, out var parsedValue) ? CreateComparisonExpression(parsedValue, selector, ExpressionType.Equal) : null);
        }

        foreach (var op in (ReadOnlySpan<KeyValueOperator>)[KeyValueOperator.LessThan, KeyValueOperator.LessThanOrEqual, KeyValueOperator.GreaterThan, KeyValueOperator.GreaterThanOrEqual])
        {
            if (SupportsComparison(typeof(TValue), GetExpressionType(op)))
            {
                AddHandlerCore(key, op, value => CreateRangeExpression(RangeSyntax.ParseComparison(op, value, parser), selector));
            }
        }
    }

    /// <summary>Registers a custom expression handler for a property key and operator.</summary>
    /// <param name="key">The property key to handle.</param>
    /// <param name="op">The operator to handle.</param>
    /// <param name="handler">Function that creates the filter expression from the query value.</param>
    public void AddHandler(string key, KeyValueOperator op, Func<string, Expression<Func<T, bool>>> handler)
    {
        ArgumentNullException.ThrowIfNull(handler);
        var lowerKey = key.ToLowerInvariant();
        _handlers[new ExpressionFilterKey(lowerKey, op)] = handler;
        _keys.Add(lowerKey);
    }

    /// <summary>Registers a custom expression handler for a property key with equality operator.</summary>
    /// <param name="key">The property key to handle.</param>
    /// <param name="handler">Function that creates the filter expression from the query value.</param>
    public void AddHandler(string key, Func<string, Expression<Func<T, bool>>> handler)
    {
        AddHandler(key, KeyValueOperator.EqualTo, handler);
    }

    /// <summary>Sets the handler for free-text search terms without a property key.</summary>
    /// <param name="handler">The function to create filter expressions for free-text queries.</param>
    public void SetFreeTextHandler(FreeTextExpressionHandler<T>? handler)
    {
        _freeTextHandler = handler;
    }

    /// <summary>Sets the handler for property keys that don't have a registered handler.</summary>
    /// <param name="handler">The function to create filter expressions for unhandled properties.</param>
    public void SetUnhandledPropertyHandler(UnhandledPropertyExpressionHandler<T>? handler)
    {
        _unhandledPropertyHandler = handler;
    }

    /// <summary>Builds a query from a query string.</summary>
    /// <param name="query">The query string to parse.</param>
    /// <returns>A compiled expression query that can be applied to an <see cref="IQueryable{T}"/>.</returns>
    /// <exception cref="QueryTooComplexException">The query is too complex to be evaluated.</exception>
    /// <exception cref="InvalidQueryException"><see cref="Strict"/> is <see langword="true"/> and the query has diagnostics.</exception>
    public ExpressionQuery<T> Build(string query)
    {
        ArgumentNullException.ThrowIfNull(query);

        if (string.IsNullOrWhiteSpace(query))
            return new ExpressionQuery<T>(query, predicate: null, diagnostics: []);

        var syntax = QuerySyntax.Parse(query, out var diagnostics);
        diagnostics = QuerySyntax.AddUnknownKeyDiagnostics(syntax, diagnostics, IsKnownKey);
        if (Strict && diagnostics.Count > 0)
            throw new InvalidQueryException(query, diagnostics);

        var tree = BoundQuery.CreateTree(syntax);
        if (tree is not BoundGroupQuery group)
            return new ExpressionQuery<T>(query, CreateExpression(tree), diagnostics);

        // Combining the terms pairwise with AndAlso/OrElse would rebind the parameter of the whole expression built
        // so far at every step, which is quadratic. Instead, rebind each term once onto a shared parameter.
        var parameter = Expression.Parameter(typeof(T), "item");
        var filter = Expression.Lambda<Func<T, bool>>(CreateBody(group, parameter), parameter);
        return new ExpressionQuery<T>(query, filter, diagnostics);
    }

    private Expression CreateBody(BoundQuery node, ParameterExpression parameter)
    {
        if (node is not BoundGroupQuery group)
        {
            var expression = CreateExpression(node);
            return new ReplaceParameterVisitor(expression.Parameters[0], parameter).Visit(expression.Body);
        }

        var operands = new Expression[group.Operands.Length];
        var cumulativeTermCounts = new int[operands.Length];
        var termCount = 0;
        for (var i = 0; i < operands.Length; i++)
        {
            var operand = group.Operands[i];
            operands[i] = CreateBody(operand, parameter);
            termCount += operand is BoundGroupQuery operandGroup ? operandGroup.TermCount : 1;
            cumulativeTermCounts[i] = termCount;
        }

        return Combine(operands, cumulativeTermCounts, previousTermCount: 0, group.IsAnd ? ExpressionType.AndAlso : ExpressionType.OrElse);
    }

    // A key without a handler is searched as text, unless the unhandled property handler takes it
    private bool IsKnownKey(string key) => _unhandledPropertyHandler is not null || _keys.Contains(key.ToLowerInvariant());

    /// <summary>
    /// Combines the operands as a balanced tree, keeping their order. A left-leaning chain would be as deep as the
    /// number of operands, and compiling or translating the expression recurses through that depth. Each side gets about half
    /// of the terms, rather than half of the operands, so that nesting groups with many operands does not add up their depths.
    /// </summary>
    private static Expression Combine(ReadOnlySpan<Expression> operands, ReadOnlySpan<int> cumulativeTermCounts, int previousTermCount, ExpressionType combination)
    {
        if (operands.Length == 1)
            return operands[0];

        // The operands before 'split' have at most half of the terms, unless the first one has more
        var half = previousTermCount + ((cumulativeTermCounts[^1] - previousTermCount) / 2);
        var index = cumulativeTermCounts.BinarySearch(half);
        var split = Math.Clamp(index >= 0 ? index + 1 : ~index, 1, operands.Length - 1);

        return Expression.MakeBinary(
            combination,
            Combine(operands[..split], cumulativeTermCounts[..split], previousTermCount, combination),
            Combine(operands[split..], cumulativeTermCounts[split..], cumulativeTermCounts[split - 1], combination));
    }

    private Expression<Func<T, bool>> CreateExpression(BoundQuery node)
    {
        return node switch
        {
            BoundTextQuery textQuery => CreateExpression(textQuery),
            BoundKeyValueQuery keyValueQuery => CreateExpression(keyValueQuery),
            _ => throw new ArgumentOutOfRangeException(nameof(node), $"Unexpected node: {node.GetType()}"),
        };
    }

    private Expression<Func<T, bool>> CreateExpression(BoundTextQuery node)
    {
        if (_freeTextHandler is null)
        {
            // Free text is not supported, so it never matches, and its negation always does
            return CreateConstantExpression(node.IsNegated);
        }

        var expression = _freeTextHandler(node.Text);
        return node.IsNegated ? expression.Negate() : expression;
    }

    private Expression<Func<T, bool>> CreateExpression(BoundKeyValueQuery node)
    {
        var key = node.Key.ToLowerInvariant();
        var value = node.Value;
        var op = node.Operator;

        // Try to find a handler for the exact operator
        if (_handlers.TryGetValue(new ExpressionFilterKey(key, op), out var handler))
        {
            var expression = handler(value);
            if (expression is null)
                return CreateConstantExpression(node.IsNegated);

            return node.IsNegated ? expression.Negate() : expression;
        }

        // For NotEqualTo, try to find EqualTo handler and negate
        if (op == KeyValueOperator.NotEqualTo && _handlers.TryGetValue(new ExpressionFilterKey(key, KeyValueOperator.EqualTo), out handler))
        {
            var expression = handler(value);
            if (expression is null)
                return CreateConstantExpression(node.IsNegated);

            return node.IsNegated ? expression : expression.Negate();
        }

        // The key is known, but not with this operator: the term matches nothing
        if (_keys.Contains(key))
            return CreateConstantExpression(node.IsNegated);

        // Try unhandled property handler
        if (_unhandledPropertyHandler is not null)
        {
            var expression = _unhandledPropertyHandler(node.Key, op, value);
            if (expression is not null)
                return node.IsNegated ? expression.Negate() : expression;
        }

        // Fall back to free text
        return CreateExpression(new BoundTextQuery(node.IsNegated, $"{node.Key}{op.ToQueryText()}{node.Value}"));
    }

    /// <summary>
    /// Determines whether <see cref="Expression.MakeBinary(ExpressionType, Expression, Expression)"/> can compare two values of
    /// <paramref name="type"/>, so the operator is worth registering for it.
    /// </summary>
    private static bool SupportsComparison(Type type, ExpressionType comparison)
    {
        // Unwrap Nullable<T>: the comparison operators are lifted, so an int? property is still orderable
        type = Nullable.GetUnderlyingType(type) ?? type;

        // The built-in numeric types implement < with an IL instruction, so there is no operator method to find.
        // The enums, nint and nuint are converted to one of them, see GetOrderedComparisonType.
        if (type.IsEnum ||
            type == typeof(sbyte) || type == typeof(short) || type == typeof(int) || type == typeof(long) ||
            type == typeof(byte) || type == typeof(ushort) || type == typeof(uint) || type == typeof(ulong) ||
            type == typeof(nint) || type == typeof(nuint) || type == typeof(char) ||
            type == typeof(float) || type == typeof(double) ||
            (type == typeof(bool) && comparison is ExpressionType.Equal))
        {
            return true;
        }

        // Everything else that can be compared exposes an operator method: decimal, DateTime, DateTimeOffset,
        // DateOnly, TimeOnly, TimeSpan, Half, Int128, UInt128, BigInteger, and any user-defined type.
        // Probing for it also keeps types that cannot be ordered, such as Guid, out of the comparison path
        // instead of letting Expression.LessThan throw. A type can have other overloads, such as BigInteger < long.
        var methodName = comparison switch
        {
            ExpressionType.Equal => "op_Equality",
            ExpressionType.LessThan => "op_LessThan",
            ExpressionType.LessThanOrEqual => "op_LessThanOrEqual",
            ExpressionType.GreaterThan => "op_GreaterThan",
            ExpressionType.GreaterThanOrEqual => "op_GreaterThanOrEqual",
            _ => throw new ArgumentOutOfRangeException(nameof(comparison), comparison, message: null),
        };

        var method = type.GetMethod(methodName, BindingFlags.Public | BindingFlags.Static, [type, type]);
        return method is not null && method.ReturnType == typeof(bool) && method.GetParameters().All(parameter => parameter.ParameterType == type);
    }

    private static ExpressionType GetExpressionType(KeyValueOperator op)
    {
        return op switch
        {
            KeyValueOperator.LessThan => ExpressionType.LessThan,
            KeyValueOperator.LessThanOrEqual => ExpressionType.LessThanOrEqual,
            KeyValueOperator.GreaterThan => ExpressionType.GreaterThan,
            KeyValueOperator.GreaterThanOrEqual => ExpressionType.GreaterThanOrEqual,
            _ => ExpressionType.Equal,
        };
    }

    private static Expression<Func<T, bool>> CreateComparisonExpression<TValue>(
        TValue value,
        Expression<Func<T, TValue>> selector,
        ExpressionType comparison)
    {
        var box = new QueryValueStore<TValue>(value);
        var valueExpression = Expression.PropertyOrField(Expression.Constant(box), nameof(QueryValueStore<TValue>.Value));

        Expression left = selector.Body;
        Expression right = valueExpression;

        // Equality is defined for enums and keeps working with a column stored as text. The ordered comparisons are not,
        // so compare the underlying numeric values: (int)item.Status < (int)value.
        if (comparison is not ExpressionType.Equal && GetOrderedComparisonType(typeof(TValue)) is { } comparisonType)
        {
            left = Expression.Convert(left, comparisonType);
            right = Expression.Convert(right, comparisonType);
        }

        var body = comparison is ExpressionType.Equal ? CreateEqualityExpression(left, right) : Expression.MakeBinary(comparison, left, right);
        return Expression.Lambda<Func<T, bool>>(body, selector.Parameters);
    }

    /// <summary>
    /// Compares two values with the <c>==</c> operator of their type, or with <see cref="object.Equals(object, object)"/> when it has none:
    /// <see cref="Expression.Equal(Expression, Expression)"/> then throws for a struct, and compares the references for a class.
    /// </summary>
    private static Expression CreateEqualityExpression(Expression left, Expression right)
    {
        if (left.Type.IsValueType)
        {
            if (SupportsComparison(left.Type, ExpressionType.Equal))
                return Expression.Equal(left, right);
        }
        else
        {
            // Without a method, the expression compares the references
            var equality = Expression.Equal(left, right);
            if (equality.Method is not null && equality.Type == typeof(bool))
                return equality;
        }

        return Expression.Call(ObjectEqualsMethod, Expression.Convert(left, typeof(object)), Expression.Convert(right, typeof(object)));
    }

    /// <summary>
    /// Returns the numeric type to convert the values to before an ordered comparison, for the types System.Linq.Expressions
    /// only compares for equality: an enum is compared as its underlying type, and <see cref="nint"/> and <see cref="nuint"/>
    /// as 64-bit integers. The type is nullable when <paramref name="type"/> is. Returns <see langword="null"/> for other types.
    /// </summary>
    private static Type? GetOrderedComparisonType(Type type)
    {
        var nullableType = Nullable.GetUnderlyingType(type);
        var valueType = nullableType ?? type;

        Type comparisonType;
        if (valueType == typeof(nint))
        {
            comparisonType = typeof(long);
        }
        else if (valueType == typeof(nuint))
        {
            comparisonType = typeof(ulong);
        }
        else if (valueType.IsEnum)
        {
            comparisonType = Enum.GetUnderlyingType(valueType);
        }
        else
        {
            return null;
        }

        if (nullableType is null)
            return comparisonType;

        // Listed explicitly rather than with MakeGenericType, which is not trim and AOT friendly
        return Type.GetTypeCode(comparisonType) switch
        {
            TypeCode.SByte => typeof(sbyte?),
            TypeCode.Byte => typeof(byte?),
            TypeCode.Int16 => typeof(short?),
            TypeCode.UInt16 => typeof(ushort?),
            TypeCode.Int32 => typeof(int?),
            TypeCode.UInt32 => typeof(uint?),
            TypeCode.Int64 => typeof(long?),
            TypeCode.UInt64 => typeof(ulong?),
            TypeCode.Char => typeof(char?),
            _ => throw new NotSupportedException($"The underlying type of '{valueType}' is not supported"),
        };
    }

    /// <summary>Creates the condition that the property is in the range, or returns <see langword="null"/> when the value was not parsed to a range.</summary>
    private static Expression<Func<T, bool>>? CreateRangeExpression<TValue>(RangeSyntax<TValue>? range, Expression<Func<T, TValue>> selector)
    {
        switch (range)
        {
            case BinaryRangeSyntax<TValue> binary:
                if (binary.LowerBound is null || binary.UpperBound is null)
                    return CreateConstantExpression(value: false);

                var lowerExpression = CreateComparisonExpression(
                    binary.LowerBound,
                    selector,
                    binary.LowerBoundIncluded ? ExpressionType.GreaterThanOrEqual : ExpressionType.GreaterThan);

                var upperExpression = CreateComparisonExpression(
                    binary.UpperBound,
                    selector,
                    binary.UpperBoundIncluded ? ExpressionType.LessThanOrEqual : ExpressionType.LessThan);

                return ExcludeNull(selector, lowerExpression.AndAlso(upperExpression));

            case UnaryRangeSyntax<TValue> { Operator: KeyValueOperator.EqualTo } unary:
                return CreateComparisonExpression(unary.Operand, selector, ExpressionType.Equal);

            case UnaryRangeSyntax<TValue> unary:
                if (unary.Operand is null)
                    return CreateConstantExpression(value: false);

                return ExcludeNull(selector, CreateComparisonExpression(unary.Operand, selector, GetExpressionType(unary.Operator)));

            default:
                return null;
        }
    }

    /// <summary>
    /// Adds a null check to an ordered comparison. The operators of a nullable value type are false for <see langword="null"/>,
    /// but the ones of a reference type, such as <see cref="Version"/>, can order it before the other values.
    /// </summary>
    private static Expression<Func<T, bool>> ExcludeNull<TValue>(Expression<Func<T, TValue>> selector, Expression<Func<T, bool>> comparison)
    {
        if (typeof(TValue).IsValueType)
            return comparison;

        var notNull = Expression.ReferenceNotEqual(selector.Body, Expression.Constant(value: null, typeof(TValue)));
        return Expression.Lambda<Func<T, bool>>(notNull, selector.Parameters).AndAlso(comparison);
    }

    private static Expression<Func<T, bool>> CreateConstantExpression(bool value)
    {
        var parameter = Expression.Parameter(typeof(T), "item");
        return Expression.Lambda<Func<T, bool>>(Expression.Constant(value), parameter);
    }

    private sealed class ReplaceParameterVisitor(ParameterExpression oldParameter, ParameterExpression newParameter) : ExpressionVisitor
    {
        protected override Expression VisitParameter(ParameterExpression node)
        {
            return node == oldParameter ? newParameter : base.VisitParameter(node);
        }
    }

    private readonly record struct ExpressionFilterKey(string Key, KeyValueOperator Operator);
}
