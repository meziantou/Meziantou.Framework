using System.Linq.Expressions;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using Meziantou.Framework.Json;

namespace Meziantou.Framework.Tds.QueryEngine;

[SuppressMessage("Performance", "CA1859:Use concrete types when possible for improved performance", Justification = "Expression tree builders intentionally return Expression for composability.")]
[RequiresUnreferencedCode(TdsQueryEngine.RequiresUnreferencedCodeMessage)]
[RequiresDynamicCode(TdsQueryEngine.RequiresDynamicCodeMessage)]
internal static class SqlFunctions
{
    /// <summary>
    /// The number of steps the evaluation of a JSON path can take, for each row. It is far more than what the paths of an
    /// application need, and takes less than a few seconds.
    /// </summary>
    private const long MaximumJsonPathWork = 10_000_000;

    /// <summary>The number of nodes that a JSON path, or a segment of it, can select.</summary>
    private const int MaximumJsonPathResults = 1_000_000;

    /// <summary>
    /// The last argument of the calls that need the cancellation token of the query. The builders of the functions do not
    /// get it, so the query engine replaces this expression.
    /// </summary>
    internal static readonly MemberExpression CancellationTokenPlaceholder = CaptureCancellationToken(CancellationToken.None);

    /// <summary>
    /// Creates an expression that reads a token from a captured object, as the closure of a lambda expression does. A query
    /// provider makes a parameter of it, whereas it can refuse a constant, or consider that each constant is another query.
    /// </summary>
    internal static MemberExpression CaptureCancellationToken(CancellationToken cancellationToken)
    {
        return Expression.Property(Expression.Constant(new CapturedCancellationToken(cancellationToken)), nameof(CapturedCancellationToken.Token));
    }

    internal static IDictionary<string, TdsQueryScalarFunction> CreateDefaultScalarFunctions()
    {
        return new Dictionary<string, TdsQueryScalarFunction>(StringComparer.OrdinalIgnoreCase)
        {
            ["UPPER"] = BuildUpperInvariantFunction,
            ["LOWER"] = BuildLowerInvariantFunction,
            ["LEN"] = BuildLenFunction,
            ["CONCAT"] = BuildConcatFunction,
            ["LTRIM"] = BuildLTrimFunction,
            ["RTRIM"] = BuildRTrimFunction,
            ["TRIM"] = BuildTrimFunction,
            ["LEFT"] = BuildLeftFunction,
            ["RIGHT"] = BuildRightFunction,
            ["SUBSTRING"] = BuildSubstringFunction,
            ["REPLACE"] = BuildReplaceFunction,
            ["TRANSLATE"] = BuildTranslateFunction,
            ["STUFF"] = BuildStuffFunction,
            ["STRING_ESCAPE"] = BuildStringEscapeFunction,
            ["FORMAT"] = BuildFormatFunction,
            ["ISNULL"] = BuildIsNullFunction,
            ["CHOOSE"] = BuildChooseFunction,
            ["GETDATE"] = _ => BuildGetDateFunction(),
            ["SYSDATETIME"] = _ => BuildSysDateTimeFunction(),
            ["EOMONTH"] = BuildEoMonthFunction,
            ["YEAR"] = BuildYearFunction,
            ["MONTH"] = BuildMonthFunction,
            ["DAY"] = BuildDayFunction,
            ["ABS"] = BuildAbsFunction,
            ["ROUND"] = BuildRoundFunction,
            ["CEILING"] = BuildCeilingFunction,
            ["FLOOR"] = BuildFloorFunction,
            ["POWER"] = BuildPowerFunction,
            ["SQRT"] = BuildSqrtFunction,
            ["EXP"] = BuildExpFunction,
            ["LOG"] = BuildLogFunction,
            ["SIN"] = BuildSinFunction,
            ["COS"] = BuildCosFunction,
            ["TAN"] = BuildTanFunction,
            ["ASIN"] = BuildAsinFunction,
            ["ACOS"] = BuildAcosFunction,
            ["ATAN"] = BuildAtanFunction,
            ["ATN2"] = BuildAtn2Function,
            ["COT"] = BuildCotFunction,
            ["ISJSON"] = BuildIsJsonFunction,
            ["JSON_VALUE"] = BuildJsonValueFunction,
            ["JSON_PATH_EXISTS"] = BuildJsonPathExistsFunction,
            ["JSON_QUERY"] = BuildJsonQueryFunction,
        };
    }

    private static Expression BuildUpperInvariantFunction(IReadOnlyList<Expression> arguments)
    {
        ValidateArgCount(arguments, expectedCount: 1, "UPPER");
        var value = EnsureString(arguments[0]);
        return PropagateNull(Expression.Call(value, typeof(string).GetMethod(nameof(string.ToUpperInvariant), Type.EmptyTypes)!), value);
    }

    private static Expression BuildLowerInvariantFunction(IReadOnlyList<Expression> arguments)
    {
        ValidateArgCount(arguments, expectedCount: 1, "LOWER");
        var value = EnsureString(arguments[0]);
        return PropagateNull(Expression.Call(value, typeof(string).GetMethod(nameof(string.ToLowerInvariant), Type.EmptyTypes)!), value);
    }

    private static Expression BuildLenFunction(IReadOnlyList<Expression> arguments)
    {
        ValidateArgCount(arguments, expectedCount: 1, "LEN");
        var value = EnsureString(arguments[0]);
        return PropagateNull(EngineExpressions.Length(value), value);
    }

    private static Expression BuildConcatFunction(IReadOnlyList<Expression> arguments)
    {
        if (arguments.Count == 0)
        {
            throw new TdsQueryEngineException("CONCAT requires at least one argument.");
        }

        if (arguments.Count == 1)
        {
            return EnsureString(arguments[0]);
        }

        var stringArguments = arguments.Select(EnsureString);
        return Expression.Call(typeof(string).GetMethod(nameof(string.Concat), [typeof(string[])])!, Expression.NewArrayInit(typeof(string), stringArguments));
    }

    private static Expression BuildLTrimFunction(IReadOnlyList<Expression> arguments)
    {
        ValidateArgCount(arguments, expectedCount: 1, "LTRIM");
        var value = EnsureString(arguments[0]);
        return PropagateNull(EngineExpressions.TrimSpaces(value, start: true, end: false), value);
    }

    private static Expression BuildRTrimFunction(IReadOnlyList<Expression> arguments)
    {
        ValidateArgCount(arguments, expectedCount: 1, "RTRIM");
        var value = EnsureString(arguments[0]);
        return PropagateNull(EngineExpressions.TrimSpaces(value, start: false, end: true), value);
    }

    private static Expression BuildTrimFunction(IReadOnlyList<Expression> arguments)
    {
        ValidateArgCount(arguments, expectedCount: 1, "TRIM");
        var value = EnsureString(arguments[0]);
        return PropagateNull(EngineExpressions.TrimSpaces(value, start: true, end: true), value);
    }

    private static Expression BuildLeftFunction(IReadOnlyList<Expression> arguments)
    {
        ValidateArgCount(arguments, expectedCount: 2, "LEFT");
        return CallPropagatingNull(
            values => CallCore(nameof(LeftCore), EnsureString(arguments[0]), values[0]),
            (arguments[1], typeof(int)));
    }

    private static Expression BuildRightFunction(IReadOnlyList<Expression> arguments)
    {
        ValidateArgCount(arguments, expectedCount: 2, "RIGHT");
        return CallPropagatingNull(
            values => CallCore(nameof(RightCore), EnsureString(arguments[0]), values[0]),
            (arguments[1], typeof(int)));
    }

    private static Expression BuildSubstringFunction(IReadOnlyList<Expression> arguments)
    {
        ValidateArgCount(arguments, expectedCount: 3, "SUBSTRING");
        return CallPropagatingNull(
            values => CallCore(nameof(SubstringCore), EnsureString(arguments[0]), values[0], values[1]),
            (arguments[1], typeof(int)),
            (arguments[2], typeof(int)));
    }

    private static Expression BuildReplaceFunction(IReadOnlyList<Expression> arguments)
    {
        ValidateArgCount(arguments, expectedCount: 3, "REPLACE");
        var value = EnsureString(arguments[0]);
        var oldValue = EnsureString(arguments[1]);
        var newValue = EnsureString(arguments[2]);
        Expression replace = Expression.Call(value, typeof(string).GetMethod(nameof(string.Replace), [typeof(string), typeof(string)])!, oldValue, newValue);
        if (oldValue is not ConstantExpression { Value: string { Length: > 0 } })
        {
            // An empty pattern matches nothing in T-SQL, while string.Replace throws. The tree keeps string.Replace,
            // which a query provider such as EF Core can translate.
            replace = Expression.Condition(Expression.Equal(oldValue, Expression.Constant(string.Empty)), value, replace);
        }

        return PropagateNull(
            replace,
            value,
            oldValue,
            newValue);
    }

    private static Expression BuildTranslateFunction(IReadOnlyList<Expression> arguments)
    {
        ValidateArgCount(arguments, expectedCount: 3, "TRANSLATE");
        return Expression.Call(
            typeof(SqlFunctions).GetMethod(nameof(TranslateCore), System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static)!,
            EnsureString(arguments[0]),
            EnsureString(arguments[1]),
            EnsureString(arguments[2]));
    }

    private static Expression BuildStuffFunction(IReadOnlyList<Expression> arguments)
    {
        ValidateArgCount(arguments, expectedCount: 4, "STUFF");
        return CallPropagatingNull(
            values => CallCore(nameof(StuffCore), EnsureString(arguments[0]), values[0], values[1], EnsureString(arguments[3])),
            (arguments[1], typeof(int)),
            (arguments[2], typeof(int)));
    }

    private static Expression BuildStringEscapeFunction(IReadOnlyList<Expression> arguments)
    {
        ValidateArgCount(arguments, expectedCount: 2, "STRING_ESCAPE");
        return Expression.Call(
            typeof(SqlFunctions).GetMethod(nameof(StringEscapeCore), System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static)!,
            EnsureString(arguments[0]),
            EnsureString(arguments[1]));
    }

    private static Expression BuildFormatFunction(IReadOnlyList<Expression> arguments)
    {
        ValidateArgCount(arguments, expectedCount: 2, "FORMAT");
        return Expression.Call(
            typeof(SqlFunctions).GetMethod(nameof(FormatCore), System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static)!,
            Expression.Convert(arguments[0], typeof(object)),
            EnsureString(arguments[1]));
    }

    private static Expression BuildIsNullFunction(IReadOnlyList<Expression> arguments)
    {
        ValidateArgCount(arguments, expectedCount: 2, "ISNULL");
        var left = EnsureNullable(arguments[0]);
        var right = ConvertExpression(EnsureNullable(arguments[1]), left.Type);
        return Expression.Coalesce(left, right);
    }

    private static Expression BuildChooseFunction(IReadOnlyList<Expression> arguments)
    {
        if (arguments.Count < 2)
        {
            throw new TdsQueryEngineException("CHOOSE requires an index and at least one choice.");
        }

        var choices = UnifyTypes(arguments.Skip(1).Select(EnsureNullable).ToArray());
        return CallPropagatingNull(
            values =>
            {
                Expression result = Expression.Constant(null, choices[0].Type);
                for (var i = choices.Length - 1; i >= 0; i--)
                {
                    result = Expression.Condition(
                        Expression.Equal(values[0], Expression.Constant(i + 1)),
                        choices[i],
                        result);
                }

                return result;
            },
            (arguments[0], typeof(int)));
    }

    private static Expression BuildGetDateFunction()
    {
        return Expression.Property(null, typeof(DateTime).GetProperty(nameof(DateTime.UtcNow))!);
    }

    private static Expression BuildSysDateTimeFunction()
    {
        return BuildGetDateFunction();
    }

    private static Expression BuildEoMonthFunction(IReadOnlyList<Expression> arguments)
    {
        if (arguments.Count is < 1 or > 2)
        {
            throw new TdsQueryEngineException("EOMONTH requires one date argument and an optional month offset.");
        }

        return CallPropagatingNull(
            values => CallCore(nameof(EoMonthCore), values[0], values[1]),
            (arguments[0], typeof(DateTime)),
            (arguments.Count == 2 ? arguments[1] : Expression.Constant(0), typeof(int)));
    }

    private static Expression BuildYearFunction(IReadOnlyList<Expression> arguments)
    {
        ValidateArgCount(arguments, expectedCount: 1, "YEAR");
        return CallPropagatingNull(values => Expression.Property(values[0], nameof(DateTime.Year)), (arguments[0], typeof(DateTime)));
    }

    private static Expression BuildMonthFunction(IReadOnlyList<Expression> arguments)
    {
        ValidateArgCount(arguments, expectedCount: 1, "MONTH");
        return CallPropagatingNull(values => Expression.Property(values[0], nameof(DateTime.Month)), (arguments[0], typeof(DateTime)));
    }

    private static Expression BuildDayFunction(IReadOnlyList<Expression> arguments)
    {
        ValidateArgCount(arguments, expectedCount: 1, "DAY");
        return CallPropagatingNull(values => Expression.Property(values[0], nameof(DateTime.Day)), (arguments[0], typeof(DateTime)));
    }

    private static Expression BuildAbsFunction(IReadOnlyList<Expression> arguments)
    {
        ValidateArgCount(arguments, expectedCount: 1, "ABS");
        var value = arguments[0];
        var type = Nullable.GetUnderlyingType(value.Type) ?? value.Type;
        var method = type switch
        {
            _ when type == typeof(decimal) => typeof(decimal).GetMethod(nameof(decimal.Abs), [typeof(decimal)]),
            _ when type == typeof(double) => typeof(Math).GetMethod(nameof(Math.Abs), [typeof(double)]),
            _ when type == typeof(float) => typeof(Math).GetMethod(nameof(Math.Abs), [typeof(float)]),
            _ when type == typeof(long) => typeof(Math).GetMethod(nameof(Math.Abs), [typeof(long)]),
            _ when type == typeof(int) => typeof(Math).GetMethod(nameof(Math.Abs), [typeof(int)]),
            _ when type == typeof(short) => typeof(Math).GetMethod(nameof(Math.Abs), [typeof(short)]),
            _ when type == typeof(sbyte) => typeof(Math).GetMethod(nameof(Math.Abs), [typeof(sbyte)]),
            _ => null,
        };
        if (method is not null)
        {
            return CallPropagatingNull(values => Expression.Call(method, values[0]), (value, type));
        }

        if (type == typeof(byte) || type == typeof(ushort) || type == typeof(uint) || type == typeof(ulong))
        {
            return value;
        }

        // The NULL literal has no type
        return value is ConstantExpression { Value: null }
            ? Expression.Constant(null, typeof(int?))
            : throw new TdsQueryEngineException($"ABS does not support type '{type.Name}'.");
    }

    private static Expression BuildRoundFunction(IReadOnlyList<Expression> arguments)
    {
        if (arguments.Count is not (2 or 3))
        {
            throw new TdsQueryEngineException("ROUND requires two or three arguments.");
        }

        return CallPropagatingNull(
            values =>
            {
                // T-SQL rounds midpoint values away from zero whereas Math.Round(double, int) defaults to ties-to-even.
                // Math.Round only takes 0 to 15 digits, so it stays in the tree, which a query provider such as EF Core
                // can translate, for the lengths it accepts.
                if (values[1] is ConstantExpression { Value: int and >= 0 and <= 15 } && values[2] is ConstantExpression { Value: 0 })
                {
                    return Expression.Call(
                        typeof(Math).GetMethod(nameof(Math.Round), [typeof(double), typeof(int), typeof(MidpointRounding)])!,
                        values[0],
                        values[1],
                        Expression.Constant(MidpointRounding.AwayFromZero));
                }

                return CallCore(nameof(RoundCore), values);
            },
            (arguments[0], typeof(double)),
            (arguments[1], typeof(int)),
            (arguments.Count == 3 ? arguments[2] : Expression.Constant(0), typeof(int)));
    }

    /// <param name="value">The number.</param>
    /// <param name="length">The number of digits after the decimal point.</param>
    /// <param name="function">0 to round the number, another value to truncate it.</param>
    private static double RoundCore(double value, int length, int function)
    {
        var rounding = function is 0 ? MidpointRounding.AwayFromZero : MidpointRounding.ToZero;
        if (length is >= 0 and <= 15)
        {
            return Math.Round(value, length, rounding);
        }

        // T-SQL accepts any length, and a negative one rounds the integer part: ROUND(748.58, -2) is 700
        if (value == 0 || !double.IsFinite(value))
        {
            return value;
        }

        var scale = Math.Pow(10, length);
        if (scale == 0)
        {
            return 0;
        }

        var scaled = value * scale;
        return double.IsFinite(scaled) ? Math.Round(scaled, rounding) / scale : value;
    }

    private static Expression BuildCeilingFunction(IReadOnlyList<Expression> arguments)
    {
        ValidateArgCount(arguments, expectedCount: 1, "CEILING");
        return CallPropagatingNull(values => CallMath(nameof(Math.Ceiling), values), (arguments[0], typeof(double)));
    }

    private static Expression BuildFloorFunction(IReadOnlyList<Expression> arguments)
    {
        ValidateArgCount(arguments, expectedCount: 1, "FLOOR");
        return CallPropagatingNull(values => CallMath(nameof(Math.Floor), values), (arguments[0], typeof(double)));
    }

    private static Expression BuildPowerFunction(IReadOnlyList<Expression> arguments)
    {
        ValidateArgCount(arguments, expectedCount: 2, "POWER");
        return CallPropagatingNull(
            values => EngineExpressions.CheckFloat(CallMath(nameof(Math.Pow), values)),
            (arguments[0], typeof(double)),
            (arguments[1], typeof(double)));
    }

    private static Expression BuildSqrtFunction(IReadOnlyList<Expression> arguments)
    {
        ValidateArgCount(arguments, expectedCount: 1, "SQRT");
        return CallPropagatingNull(values => EngineExpressions.CheckFloat(CallMath(nameof(Math.Sqrt), values)), (arguments[0], typeof(double)));
    }

    private static Expression BuildExpFunction(IReadOnlyList<Expression> arguments)
    {
        ValidateArgCount(arguments, expectedCount: 1, "EXP");
        return CallPropagatingNull(values => EngineExpressions.CheckFloat(CallMath(nameof(Math.Exp), values)), (arguments[0], typeof(double)));
    }

    private static Expression BuildLogFunction(IReadOnlyList<Expression> arguments)
    {
        if (arguments.Count is not (1 or 2))
        {
            throw new TdsQueryEngineException("LOG requires one or two arguments.");
        }

        return CallPropagatingNull(
            values => EngineExpressions.CheckFloat(CallMath(nameof(Math.Log), values), isInfinityInvalid: true),
            [.. arguments.Select(argument => (argument, typeof(double)))]);
    }

    private static Expression BuildSinFunction(IReadOnlyList<Expression> arguments)
    {
        ValidateArgCount(arguments, expectedCount: 1, "SIN");
        return CallPropagatingNull(values => EngineExpressions.CheckFloat(CallMath(nameof(Math.Sin), values)), (arguments[0], typeof(double)));
    }

    private static Expression BuildCosFunction(IReadOnlyList<Expression> arguments)
    {
        ValidateArgCount(arguments, expectedCount: 1, "COS");
        return CallPropagatingNull(values => EngineExpressions.CheckFloat(CallMath(nameof(Math.Cos), values)), (arguments[0], typeof(double)));
    }

    private static Expression BuildTanFunction(IReadOnlyList<Expression> arguments)
    {
        ValidateArgCount(arguments, expectedCount: 1, "TAN");
        return CallPropagatingNull(values => EngineExpressions.CheckFloat(CallMath(nameof(Math.Tan), values)), (arguments[0], typeof(double)));
    }

    private static Expression BuildAsinFunction(IReadOnlyList<Expression> arguments)
    {
        ValidateArgCount(arguments, expectedCount: 1, "ASIN");
        return CallPropagatingNull(values => EngineExpressions.CheckFloat(CallMath(nameof(Math.Asin), values)), (arguments[0], typeof(double)));
    }

    private static Expression BuildAcosFunction(IReadOnlyList<Expression> arguments)
    {
        ValidateArgCount(arguments, expectedCount: 1, "ACOS");
        return CallPropagatingNull(values => EngineExpressions.CheckFloat(CallMath(nameof(Math.Acos), values)), (arguments[0], typeof(double)));
    }

    private static Expression BuildAtanFunction(IReadOnlyList<Expression> arguments)
    {
        ValidateArgCount(arguments, expectedCount: 1, "ATAN");
        return CallPropagatingNull(values => EngineExpressions.CheckFloat(CallMath(nameof(Math.Atan), values)), (arguments[0], typeof(double)));
    }

    private static Expression BuildAtn2Function(IReadOnlyList<Expression> arguments)
    {
        ValidateArgCount(arguments, expectedCount: 2, "ATN2");
        return CallPropagatingNull(
            values => EngineExpressions.CheckFloat(CallMath(nameof(Math.Atan2), values)),
            (arguments[0], typeof(double)),
            (arguments[1], typeof(double)));
    }

    private static Expression BuildCotFunction(IReadOnlyList<Expression> arguments)
    {
        ValidateArgCount(arguments, expectedCount: 1, "COT");
        return CallPropagatingNull(values => EngineExpressions.CheckFloat(CallCore(nameof(CotCore), values)), (arguments[0], typeof(double)));
    }

    private static Expression BuildIsJsonFunction(IReadOnlyList<Expression> arguments)
    {
        if (arguments.Count is < 1 or > 2)
        {
            throw new TdsQueryEngineException("ISJSON requires one or two arguments.");
        }

        return Expression.Call(
            typeof(SqlFunctions).GetMethod(nameof(IsJsonCore), System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static)!,
            EnsureString(arguments[0]),
            arguments.Count == 2 ? EnsureString(arguments[1]) : Expression.Constant(null, typeof(string)));
    }

    private static Expression BuildJsonValueFunction(IReadOnlyList<Expression> arguments)
    {
        ValidateArgCount(arguments, expectedCount: 2, "JSON_VALUE");
        return Expression.Call(
            typeof(SqlFunctions).GetMethod(nameof(JsonValueCore), System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static)!,
            EnsureString(arguments[0]),
            EnsureString(arguments[1]),
            CancellationTokenPlaceholder);
    }

    private static Expression BuildJsonPathExistsFunction(IReadOnlyList<Expression> arguments)
    {
        ValidateArgCount(arguments, expectedCount: 2, "JSON_PATH_EXISTS");
        return Expression.Call(
            typeof(SqlFunctions).GetMethod(nameof(JsonPathExistsCore), System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static)!,
            EnsureString(arguments[0]),
            EnsureString(arguments[1]),
            CancellationTokenPlaceholder);
    }

    private static Expression BuildJsonQueryFunction(IReadOnlyList<Expression> arguments)
    {
        if (arguments.Count is < 1 or > 2)
        {
            throw new TdsQueryEngineException("JSON_QUERY requires one or two arguments.");
        }

        return Expression.Call(
            typeof(SqlFunctions).GetMethod(nameof(JsonQueryCore), System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static)!,
            EnsureString(arguments[0]),
            arguments.Count == 2 ? EnsureString(arguments[1]) : Expression.Constant("$"),
            CancellationTokenPlaceholder);
    }

    private static void ValidateArgCount(IReadOnlyList<Expression> arguments, int expectedCount, string functionName)
    {
        if (arguments.Count != expectedCount)
        {
            throw new TdsQueryEngineException($"{functionName} requires exactly {expectedCount.ToString(CultureInfo.InvariantCulture)} argument.");
        }
    }

    private static Expression ConvertExpression(Expression expression, Type targetType)
    {
        if (expression.Type == targetType)
        {
            return expression;
        }

        var conversionMethod = typeof(SqlFunctions).GetMethod(nameof(ConvertToTypeCore), System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static)!;
        var converted = Expression.Call(
            conversionMethod,
            Expression.Convert(expression, typeof(object)),
            Expression.Constant(targetType, typeof(Type)));
        return Expression.Convert(converted, targetType);
    }

    private static MethodCallExpression CallCore(string methodName, params Expression[] arguments)
    {
        return Expression.Call(typeof(SqlFunctions).GetMethod(methodName, System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static)!, arguments);
    }

    private static MethodCallExpression CallMath(string methodName, params Expression[] arguments)
    {
        return Expression.Call(typeof(Math).GetMethod(methodName, [.. arguments.Select(argument => argument.Type)])!, arguments);
    }

    /// <summary>Converts the arguments of a function to value types, and builds a result that is NULL when one of them is.</summary>
    private static Expression CallPropagatingNull(Func<Expression[], Expression> build, params (Expression Value, Type Type)[] arguments)
    {
        var values = new Expression[arguments.Length];
        var nullableValues = new List<Expression>();
        for (var i = 0; i < arguments.Length; i++)
        {
            var (value, type) = arguments[i];
            if (!CanBeNull(value))
            {
                values[i] = value is UnaryExpression { NodeType: ExpressionType.Convert } conversion && conversion.Operand.Type == type ? conversion.Operand : ConvertExpression(value, type);
                continue;
            }

            var nullableValue = ConvertExpression(value, typeof(Nullable<>).MakeGenericType(type));
            nullableValues.Add(nullableValue);
            values[i] = Expression.Property(nullableValue, nameof(Nullable<>.Value));
        }

        return PropagateNull(build(values), [.. nullableValues]);
    }

    /// <summary>Converts the values that a function chooses from to the same type. The values that can be NULL must be nullable.</summary>
    private static Expression[] UnifyTypes(Expression[] values)
    {
        var type = NumericTypes.GetCommonType(values);
        return [.. values.Select(value => value is ConstantExpression { Value: null } ? Expression.Constant(null, type) : ConvertExpression(value, type))];
    }

    /// <summary>Builds an expression evaluating to NULL when any of <paramref name="values" /> is NULL, and to <paramref name="result" /> otherwise.</summary>
    /// <remarks>SQL scalar functions propagate NULL, while the .NET members they map to throw on a null instance or argument.</remarks>
    private static Expression PropagateNull(Expression result, params Expression[] values)
    {
        Expression? isNull = null;
        foreach (var value in values)
        {
            if (!CanBeNull(value))
            {
                continue;
            }

            var check = Expression.Equal(value, Expression.Constant(null, value.Type));
            isNull = isNull is null ? check : Expression.OrElse(isNull, check);
        }

        if (isNull is null)
        {
            return result;
        }

        result = EnsureNullable(result);
        return Expression.Condition(isNull, Expression.Constant(null, result.Type), result);
    }

    /// <summary>Returns whether the expression can evaluate to NULL at run time.</summary>
    private static bool CanBeNull(Expression expression)
    {
        if (expression.Type.IsValueType && Nullable.GetUnderlyingType(expression.Type) is null)
        {
            return false;
        }

        return expression is not ConstantExpression { Value: not null };
    }

    private static Expression EnsureNullable(Expression expression)
    {
        if (!expression.Type.IsValueType || Nullable.GetUnderlyingType(expression.Type) is not null)
        {
            return expression;
        }

        return Expression.Convert(expression, typeof(Nullable<>).MakeGenericType(expression.Type));
    }

    internal static Expression EnsureString(Expression expression)
    {
        if (expression.Type == typeof(string))
        {
            return expression;
        }

        return Expression.Call(
            typeof(SqlFunctions).GetMethod(nameof(ToStringCore), System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static)!,
            Expression.Convert(expression, typeof(object)));
    }

    internal static string? ToStringCore(object? value)
    {
        if (value is null or DBNull)
        {
            return null;
        }

        return Convert.ToString(value, CultureInfo.InvariantCulture);
    }

    private static object? ConvertToTypeCore(object? value, Type targetType)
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

        return SqlValueConverter.ChangeType(value, Nullable.GetUnderlyingType(targetType) ?? targetType);
    }

    private static string? LeftCore(string? value, int length)
    {
        if (value is null)
        {
            return null;
        }

        if (length < 0)
        {
            throw CreateInvalidLengthError();
        }

        return length >= value.Length ? value : value[..length];
    }

    private static string? RightCore(string? value, int length)
    {
        if (value is null)
        {
            return null;
        }

        if (length < 0)
        {
            throw new TdsQueryEngineException("Invalid length parameter passed to the right function.", errorNumber: 536);
        }

        return length >= value.Length ? value : value[(value.Length - length)..];
    }

    private static TdsQueryEngineException CreateInvalidLengthError()
    {
        return new TdsQueryEngineException("Invalid length parameter passed to the LEFT or SUBSTRING function.", errorNumber: 537);
    }

    private static string? SubstringCore(string? value, int start, int length)
    {
        if (value is null)
        {
            return null;
        }

        if (length < 0)
        {
            throw CreateInvalidLengthError();
        }

        // The positions before the first character count: a start of 0 and a length of 1 select nothing
        var startIndex = Math.Clamp((long)start - 1, 0, value.Length);
        var endIndex = Math.Clamp((long)start - 1 + length, startIndex, value.Length);
        return value[(int)startIndex..(int)endIndex];
    }

    private static string? TranslateCore(string? value, string? sourceCharacters, string? targetCharacters)
    {
        if (value is null || sourceCharacters is null || targetCharacters is null)
        {
            return null;
        }

        if (sourceCharacters.Length != targetCharacters.Length)
        {
            throw new TdsQueryEngineException("TRANSLATE requires source and target arguments with the same length.");
        }

        var mapping = new Dictionary<char, char>(sourceCharacters.Length);
        for (var i = 0; i < sourceCharacters.Length; i++)
        {
            mapping[sourceCharacters[i]] = targetCharacters[i];
        }

        var chars = value.ToCharArray();
        for (var i = 0; i < chars.Length; i++)
        {
            if (mapping.TryGetValue(chars[i], out var replacement))
            {
                chars[i] = replacement;
            }
        }

        return new string(chars);
    }

    private static string? StuffCore(string? value, int start, int length, string? replacement)
    {
        if (value is null || replacement is null)
        {
            return null;
        }

        if (start <= 0 || length < 0 || start > value.Length)
        {
            return null;
        }

        var startIndex = start - 1;
        var removeLength = Math.Min(length, value.Length - startIndex);
        return value.Remove(startIndex, removeLength).Insert(startIndex, replacement);
    }

    private static string? StringEscapeCore(string? value, string? escapeType)
    {
        if (value is null)
        {
            return null;
        }

        if (!string.Equals(escapeType, "json", StringComparison.OrdinalIgnoreCase))
        {
            throw new TdsQueryEngineException("STRING_ESCAPE currently supports only 'json'.");
        }

        return JavaScriptEncoder.Default.Encode(value);
    }

    private static string? FormatCore(object? value, string? format)
    {
        // SQL Server formats with .NET Framework, where the precision of a standard numeric format is at most 99, and
        // FORMAT returns NULL for an invalid format. .NET accepts up to 999,999,999 digits, which exhausts the memory.
        // A format of a date, such as 'M100', is a custom format: its digits are literal text.
        if (value is null || (IsNumber(value) && HasTooLargePrecision(format)))
        {
            return null;
        }

        return value is IFormattable formattable
            ? formattable.ToString(format, CultureInfo.InvariantCulture)
            : Convert.ToString(value, CultureInfo.InvariantCulture);
    }

    private static bool IsNumber(object value) => value is byte or sbyte or short or ushort or int or uint or long or ulong or float or double or decimal;

    private static bool HasTooLargePrecision(string? format)
    {
        if (format is not { Length: > 1 } || !char.IsAsciiLetter(format[0]))
        {
            return false;
        }

        // .NET ignores what follows a NUL character
        var precision = format.AsSpan(1);
        if (precision.IndexOf('\0') is >= 0 and var end)
        {
            precision = precision[..end];
        }

        if (precision.ContainsAnyExceptInRange('0', '9'))
        {
            return false;
        }

        return precision.TrimStart('0').Length > 2;
    }

    private static DateTime EoMonthCore(DateTime dateValue, int monthOffset)
    {
        DateTime target;
        try
        {
            target = dateValue.AddMonths(monthOffset);
        }
        catch (ArgumentOutOfRangeException)
        {
            throw new TdsQueryEngineException("Adding a value to a 'date' column caused an overflow.", errorNumber: 517);
        }

        var days = DateTime.DaysInMonth(target.Year, target.Month);
        return new DateTime(target.Year, target.Month, days, 0, 0, 0, target.Kind);
    }

    private static double CotCore(double value)
    {
        return 1.0d / Math.Tan(value);
    }

    private static int? IsJsonCore(string? json, string? jsonTypeConstraint)
    {
        if (json is null)
        {
            return null;
        }

        if (!TryParseJson(json, out var document))
        {
            return 0;
        }

        using (document)
        {
            var rootKind = document.RootElement.ValueKind;
            return jsonTypeConstraint switch
            {
                null => rootKind is JsonValueKind.Object or JsonValueKind.Array ? 1 : 0,
                var value when value.Equals("VALUE", StringComparison.OrdinalIgnoreCase) => rootKind != JsonValueKind.Undefined ? 1 : 0,
                var value when value.Equals("ARRAY", StringComparison.OrdinalIgnoreCase) => rootKind == JsonValueKind.Array ? 1 : 0,
                var value when value.Equals("OBJECT", StringComparison.OrdinalIgnoreCase) => rootKind == JsonValueKind.Object ? 1 : 0,
                var value when value.Equals("SCALAR", StringComparison.OrdinalIgnoreCase) => rootKind is JsonValueKind.String or JsonValueKind.Number or JsonValueKind.True or JsonValueKind.False ? 1 : 0,
                _ => throw new TdsQueryEngineException("ISJSON supports only VALUE, ARRAY, OBJECT, or SCALAR as the second argument."),
            };
        }
    }

    private static int? JsonPathExistsCore(string? json, string? path, CancellationToken cancellationToken)
    {
        if (json is null || path is null)
        {
            return null;
        }

        var node = ParseJsonNode(json, "JSON_PATH_EXISTS");
        var (jsonPath, mode) = ParseJsonPath(path, "JSON_PATH_EXISTS");
        return EvaluateJsonPath(jsonPath, node, mode, "JSON_PATH_EXISTS", path, cancellationToken).Count > 0 ? 1 : 0;
    }

    private static string? JsonValueCore(string? json, string? path, CancellationToken cancellationToken)
    {
        if (json is null || path is null)
        {
            return null;
        }

        var node = ParseJsonNode(json, "JSON_VALUE");
        var (jsonPath, mode) = ParseJsonPath(path, "JSON_VALUE");
        var result = EvaluateJsonPath(jsonPath, node, mode, "JSON_VALUE", path, cancellationToken);
        if (result.Count == 0)
        {
            if (mode == JsonPathEvaluationMode.Strict)
            {
                throw new TdsQueryEngineException($"JSON_VALUE path '{path}' did not match any value.");
            }

            return null;
        }

        return JsonNodeToSqlScalarString(result[0].Value, "JSON_VALUE", path, mode);
    }

    private static string? JsonQueryCore(string? json, string? path, CancellationToken cancellationToken)
    {
        if (json is null || path is null)
        {
            return null;
        }

        var node = ParseJsonNode(json, "JSON_QUERY");
        var (jsonPath, mode) = ParseJsonPath(path, "JSON_QUERY");
        var result = EvaluateJsonPath(jsonPath, node, mode, "JSON_QUERY", path, cancellationToken);
        if (result.Count == 0)
        {
            if (mode == JsonPathEvaluationMode.Strict)
            {
                throw new TdsQueryEngineException($"JSON_QUERY path '{path}' did not match any value.");
            }

            return null;
        }

        var matchedValue = result[0].Value;
        if (matchedValue is JsonObject or JsonArray)
        {
            return matchedValue.ToJsonString();
        }

        if (mode == JsonPathEvaluationMode.Strict)
        {
            throw new TdsQueryEngineException($"JSON_QUERY path '{path}' resolved to a scalar value.");
        }

        return null;
    }

    /// <summary>Evaluates a path, which comes from the client: a short path can select a huge number of nodes.</summary>
    private static JsonPathResult EvaluateJsonPath(JsonPath jsonPath, JsonNode node, JsonPathEvaluationMode mode, string functionName, string path, CancellationToken cancellationToken)
    {
        var options = new JsonPathEvaluationOptions
        {
            CancellationToken = cancellationToken,
            MaximumWork = MaximumJsonPathWork,
            MaximumResults = MaximumJsonPathResults,
            MaximumIntermediateResults = MaximumJsonPathResults,
        };

        try
        {
            return jsonPath.Evaluate(node, options, mode);
        }
        catch (JsonPathEvaluationException ex)
        {
            throw new TdsQueryEngineException($"{functionName} failed to evaluate path '{path}': {ex.Message}");
        }
    }

    private static (JsonPath JsonPath, JsonPathEvaluationMode Mode) ParseJsonPath(string path, string functionName)
    {
        var trimmedPath = path.Trim();
        var mode = JsonPathEvaluationMode.Lax;
        if (trimmedPath.StartsWith("strict ", StringComparison.OrdinalIgnoreCase))
        {
            mode = JsonPathEvaluationMode.Strict;
            trimmedPath = trimmedPath[7..].TrimStart();
        }
        else if (trimmedPath.StartsWith("lax ", StringComparison.OrdinalIgnoreCase))
        {
            trimmedPath = trimmedPath[4..].TrimStart();
        }

        if (trimmedPath.Length == 0)
        {
            throw new TdsQueryEngineException($"{functionName} requires a non-empty JSON path.");
        }

        try
        {
            return (JsonPath.Parse(trimmedPath), mode);
        }
        catch (FormatException ex)
        {
            throw new TdsQueryEngineException($"{functionName} path '{path}' is not a valid JSON path: {ex.Message}");
        }
    }

    private static JsonNode ParseJsonNode(string json, string functionName)
    {
        try
        {
            return JsonNode.Parse(json) ?? throw new TdsQueryEngineException($"{functionName} does not support null JSON roots.");
        }
        catch (JsonException ex)
        {
            throw new TdsQueryEngineException($"{functionName} input is not a valid JSON document: {ex.Message}");
        }
        catch (ArgumentException ex)
        {
            // The text contains an unpaired surrogate, which cannot be transcoded to UTF-8
            throw new TdsQueryEngineException($"{functionName} input is not a valid JSON document: {ex.Message}");
        }
    }

    private static string? JsonNodeToSqlScalarString(JsonNode? node, string functionName, string path, JsonPathEvaluationMode mode)
    {
        if (node is null)
        {
            return null;
        }

        var element = JsonSerializer.SerializeToElement(node);
        return element.ValueKind switch
        {
            JsonValueKind.Null => null,
            JsonValueKind.String => element.GetString(),
            JsonValueKind.Number or JsonValueKind.True or JsonValueKind.False => element.GetRawText(),
            _ => mode == JsonPathEvaluationMode.Strict
                ? throw new TdsQueryEngineException($"{functionName} path '{path}' resolved to a non-scalar value.")
                : null,
        };
    }

    private static bool TryParseJson(string json, [NotNullWhen(true)] out JsonDocument? document)
    {
        try
        {
            document = JsonDocument.Parse(json);
            return true;
        }
        catch (Exception ex) when (ex is JsonException or ArgumentException)
        {
            // ArgumentException: the text contains an unpaired surrogate, which cannot be transcoded to UTF-8
            document = null;
            return false;
        }
    }

    private sealed class CapturedCancellationToken(CancellationToken cancellationToken)
    {
        public CancellationToken Token { get; } = cancellationToken;
    }
}
