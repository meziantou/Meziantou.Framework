using System.Linq.Expressions;
using System.Reflection;

namespace Meziantou.Framework.Tds.QueryEngine;

/// <summary>
/// The operations that report the errors of SQL Server, which the .NET operators ignore. Only a compiled expression can call
/// them: <see cref="ReplaceWithTranslatableNodes"/> replaces them for the query providers that translate the expression.
/// </summary>
[RequiresUnreferencedCode(TdsQueryEngine.RequiresUnreferencedCodeMessage)]
[RequiresDynamicCode(TdsQueryEngine.RequiresDynamicCodeMessage)]
internal static class EngineExpressions
{
    /// <summary>Builds an arithmetic operation between two numbers of the same type.</summary>
    /// <param name="operation"><see cref="ExpressionType.Add"/>, <see cref="ExpressionType.Subtract"/>, <see cref="ExpressionType.Multiply"/>, <see cref="ExpressionType.Divide"/> or <see cref="ExpressionType.Modulo"/>.</param>
    public static Expression Arithmetic(ExpressionType operation, Expression left, Expression right)
    {
        var type = Nullable.GetUnderlyingType(left.Type) ?? left.Type;
        if (type == typeof(double) || type == typeof(float))
        {
            return Expression.Call(GetMethod(nameof(FloatArithmetic), left.Type), left, right, Expression.Constant(operation));
        }

        // An integer division overflows by itself, and decimal numbers have no unchecked operation
        return operation switch
        {
            ExpressionType.Add => Expression.AddChecked(left, right),
            ExpressionType.Subtract => Expression.SubtractChecked(left, right),
            ExpressionType.Multiply => Expression.MultiplyChecked(left, right),
            _ => Expression.MakeBinary(operation, left, right),
        };
    }

    /// <summary>Builds the call of a function of <see cref="Math"/> that fails when its result is not a number that a <c>float</c> column can hold.</summary>
    /// <param name="call">The call.</param>
    /// <param name="isInfinityInvalid">Whether an infinite result means that the argument is outside of the domain of the function, instead of an overflow.</param>
    public static Expression CheckFloat(MethodCallExpression call, bool isInfinityInvalid = false)
    {
        return Expression.Call(GetMethod(nameof(CheckFloatCore)), call, Expression.Constant(isInfinityInvalid));
    }

    /// <summary>Builds the length of a text, without its trailing spaces.</summary>
    public static Expression Length(Expression value) => Expression.Call(GetMethod(nameof(LengthCore)), value);

    /// <summary>Builds the removal of the spaces at the start or at the end of a text. The other white spaces stay.</summary>
    public static Expression TrimSpaces(Expression value, bool start, bool end)
    {
        return Expression.Call(GetMethod(nameof(TrimSpacesCore)), value, Expression.Constant(start), Expression.Constant(end));
    }

    /// <summary>Builds the concatenation of two texts, which is NULL when one of them is.</summary>
    public static Expression Concatenate(Expression left, Expression right) => Expression.Call(GetMethod(nameof(ConcatenateCore)), left, right);

    /// <summary>Replaces the operations with the .NET ones, which a query provider such as EF Core knows. The provider then reports its own errors.</summary>
    public static Expression ReplaceWithTranslatableNodes(Expression expression) => new TranslatableNodeVisitor().Visit(expression);

    private static MethodInfo GetMethod(string name) => typeof(EngineExpressions).GetMethod(name, BindingFlags.NonPublic | BindingFlags.Static)!;

    private static MethodInfo GetMethod(string name, Type type) => typeof(EngineExpressions).GetMethod(name, BindingFlags.NonPublic | BindingFlags.Static, [type, type, typeof(ExpressionType)])!;

    private static double? FloatArithmetic(double? left, double? right, ExpressionType operation)
    {
        return left is null || right is null ? null : FloatArithmetic(left.GetValueOrDefault(), right.GetValueOrDefault(), operation);
    }

    private static float? FloatArithmetic(float? left, float? right, ExpressionType operation)
    {
        return left is null || right is null ? null : FloatArithmetic(left.GetValueOrDefault(), right.GetValueOrDefault(), operation);
    }

    private static float FloatArithmetic(float left, float right, ExpressionType operation)
    {
        // Rounding the double result gives the float result
        var result = (float)FloatArithmetic((double)left, right, operation);
        return float.IsFinite(result) || !float.IsFinite(left) || !float.IsFinite(right) ? result : throw new OverflowException();
    }

    private static double FloatArithmetic(double left, double right, ExpressionType operation)
    {
        if (right == 0 && operation is ExpressionType.Divide or ExpressionType.Modulo)
        {
            throw new DivideByZeroException();
        }

        var result = operation switch
        {
            ExpressionType.Add => left + right,
            ExpressionType.Subtract => left - right,
            ExpressionType.Multiply => left * right,
            ExpressionType.Divide => left / right,
            _ => left % right,
        };

        // The rows of the application can contain values that a float column cannot hold
        return double.IsFinite(result) || !double.IsFinite(left) || !double.IsFinite(right) ? result : throw new OverflowException();
    }

    private static double CheckFloatCore(double value, bool isInfinityInvalid)
    {
        if (double.IsFinite(value))
        {
            return value;
        }

        throw double.IsNaN(value) || isInfinityInvalid
            ? new TdsQueryEngineException("An invalid floating point operation occurred.", errorNumber: 3623)
            : new OverflowException();
    }

    private static int LengthCore(string value) => value.AsSpan().TrimEnd(' ').Length;

    private static string TrimSpacesCore(string value, bool start, bool end)
    {
        return (start, end) switch
        {
            (true, true) => value.Trim(' '),
            (true, false) => value.TrimStart(' '),
            _ => value.TrimEnd(' '),
        };
    }

    private static string? ConcatenateCore(string? left, string? right) => left is null || right is null ? null : string.Concat(left, right);

    [RequiresUnreferencedCode(TdsQueryEngine.RequiresUnreferencedCodeMessage)]
    [RequiresDynamicCode(TdsQueryEngine.RequiresDynamicCodeMessage)]
    private sealed class TranslatableNodeVisitor : ExpressionVisitor
    {
        protected override Expression VisitBinary(BinaryExpression node)
        {
            var visitedNode = (BinaryExpression)base.VisitBinary(node);
            ExpressionType? operation = node.NodeType switch
            {
                ExpressionType.AddChecked => ExpressionType.Add,
                ExpressionType.SubtractChecked => ExpressionType.Subtract,
                ExpressionType.MultiplyChecked => ExpressionType.Multiply,
                _ => null,
            };
            return operation is null ? visitedNode : Expression.MakeBinary(operation.GetValueOrDefault(), visitedNode.Left, visitedNode.Right);
        }

        protected override Expression VisitUnary(UnaryExpression node)
        {
            var visitedNode = base.VisitUnary(node);
            return visitedNode is UnaryExpression { NodeType: ExpressionType.ConvertChecked or ExpressionType.NegateChecked } unary
                ? unary.NodeType is ExpressionType.NegateChecked ? Expression.Negate(unary.Operand) : Expression.Convert(unary.Operand, unary.Type)
                : visitedNode;
        }

        protected override Expression VisitMethodCall(MethodCallExpression node)
        {
            if (node.Method.DeclaringType != typeof(EngineExpressions))
            {
                return base.VisitMethodCall(node);
            }

            switch (node.Method.Name)
            {
                case nameof(FloatArithmetic):
                    return Expression.MakeBinary((ExpressionType)((ConstantExpression)node.Arguments[2]).Value!, Visit(node.Arguments[0]), Visit(node.Arguments[1]));

                case nameof(CheckFloatCore):
                    return Visit(node.Arguments[0]);

                case nameof(LengthCore):
                    return Expression.Property(Visit(node.Arguments[0]), nameof(string.Length));

                case nameof(TrimSpacesCore):
                    var methodName = (((ConstantExpression)node.Arguments[1]).Value, ((ConstantExpression)node.Arguments[2]).Value) switch
                    {
                        (true, true) => nameof(string.Trim),
                        (true, _) => nameof(string.TrimStart),
                        _ => nameof(string.TrimEnd),
                    };
                    return Expression.Call(Visit(node.Arguments[0]), typeof(string).GetMethod(methodName, Type.EmptyTypes)!);

                default:
                    return VisitConcatenation(node);
            }
        }

        /// <summary>Tests all the operands of a chain of concatenations at once, as a test for each operator would double the expression at each level.</summary>
        private Expression VisitConcatenation(MethodCallExpression node)
        {
            var rightOperands = new Stack<Expression>();
            Expression left = node;
            while (left is MethodCallExpression call && call.Method == node.Method)
            {
                rightOperands.Push(Visit(call.Arguments[1]));
                left = call.Arguments[0];
            }

            var result = Visit(left);
            var isNull = GetNullTest(result);
            while (rightOperands.TryPop(out var right))
            {
                result = Expression.Call(typeof(string).GetMethod(nameof(string.Concat), [typeof(string), typeof(string)])!, result, right);
                var isRightNull = GetNullTest(right);
                isNull = isNull is null || isRightNull is null ? isNull ?? isRightNull : Expression.OrElse(isNull, isRightNull);
            }

            return isNull is null ? result : Expression.Condition(isNull, Expression.Constant(null, typeof(string)), result);

            static Expression? GetNullTest(Expression operand)
            {
                return operand is ConstantExpression { Value: not null } ? null : Expression.Equal(operand, Expression.Constant(null, typeof(string)));
            }
        }
    }
}
