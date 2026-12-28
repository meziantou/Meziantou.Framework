using System.Linq.Expressions;
using System.Runtime.CompilerServices;

namespace Meziantou.Framework.Tds.QueryEngine;

internal sealed partial class TdsQueryEngineExecutor
{
    /// <summary>The nesting depth of the expressions, subqueries, joins and set operators of a statement.</summary>
    private const int MaxStatementDepth = 1000;

    /// <summary>The depth of the expression tree of a statement. A level of the statement is a few levels of the tree.</summary>
    private const int MaxExpressionDepth = 5000;

    /// <summary>
    /// The number of operations in the expression tree of a statement, the constants and parameters excluded. The stack
    /// frame of a compiled expression grows with it.
    /// </summary>
    private const int MaxExpressionSize = 50_000;

    /// <summary>The number of tables that a query can join, which is the limit of SQL Server.</summary>
    private const int MaxTablesPerQuery = 256;

    /// <summary>The number of operands of AND and OR above which the expression tree is balanced instead of being as deep as the number of operands.</summary>
    private const int MaxUnbalancedOperands = 64;

    /// <summary>The nested types cannot call the methods of the executor, which require unreferenced code.</summary>
    private static class TooComplexError
    {
        public static TdsQueryEngineException Create(Exception? innerException = null)
        {
            // The number and the message are the ones of SQL Server
            return new TdsQueryEngineException("Some part of your SQL statement is nested too deeply. Rewrite the query or break it up into smaller queries.", errorNumber: 191, innerException);
        }
    }

    /// <summary>Gives their final names to the parameters of a translated query, and prepares its expression with <see cref="PrepareExpression"/>.</summary>
    private static IQueryable PrepareQuery(IQueryable query, CancellationToken cancellationToken)
    {
        var expression = new ParameterNameVisitor().Visit(PrepareExpression(query.Expression, cancellationToken));
        return query.Provider.CreateQuery(expression);
    }

    /// <summary>
    /// Checks the size of an expression, evaluates once the values that it uses several times, and stops the query when it is canceled.
    /// </summary>
    /// <remarks>
    /// The translation uses the same <see cref="Expression"/> instance several times when an operation needs a value more
    /// than once, for instance to test whether it is NULL before calling a method. A query provider such as EF Core knows
    /// these shapes, but a compiled expression evaluates the value each time, so nested functions would double the work
    /// at each level. LINQ to objects accepts any expression, so the value is stored in a variable, and the token is
    /// checked in the query itself. The other query providers get the token from <see cref="TdsQueryEngineOptions.MaterializeAsync"/>.
    /// </remarks>
    private static Expression PrepareExpression(Expression expression, CancellationToken cancellationToken)
    {
        var collector = new SharedExpressionCollector();
        collector.Visit(expression);
        if (!collector.IsLinqToObjects)
        {
            expression = EngineExpressions.ReplaceWithTranslatableNodes(expression);
            new BoundedExpressionVisitor().Visit(expression);
            return expression;
        }

        if (!collector.HasStatements && collector.SharedExpressions.Count > 0)
        {
            expression = new SharedExpressionVisitor(collector.SharedExpressions).Visit(expression);
        }

        return new CancellationVisitor(cancellationToken).Visit(expression);
    }

    /// <summary>Combines the operands of AND or OR. Both are associative, so the result and the evaluation order do not depend on the shape of the tree.</summary>
    private static Expression CombineBooleans(List<Expression> operands, bool isAnd)
    {
        if (operands.Count <= MaxUnbalancedOperands)
        {
            return operands.Aggregate(CombinePair);
        }

        return CombineRange(0, operands.Count);

        Expression CombineRange(int start, int count)
        {
            return count == 1 ? operands[start] : CombinePair(CombineRange(start, count / 2), CombineRange(start + (count / 2), count - (count / 2)));
        }

        Expression CombinePair(Expression left, Expression right) => isAnd ? Expression.AndAlso(left, right) : Expression.OrElse(left, right);
    }

    /// <summary>Visits an expression, and fails when it is too large or too deep to be visited, compiled or run.</summary>
    private class BoundedExpressionVisitor : ExpressionVisitor
    {
        private int _depth;
        private int _size;

        [return: NotNullIfNotNull(nameof(node))]
        public override Expression? Visit(Expression? node)
        {
            if (node is null or ConstantExpression or ParameterExpression)
            {
                return base.Visit(node);
            }

            _depth++;
            _size++;
            if (_depth > MaxExpressionDepth || _size > MaxExpressionSize || !RuntimeHelpers.TryEnsureSufficientExecutionStack())
            {
                throw TooComplexError.Create();
            }

            var result = VisitNode(node);
            _depth--;
            return result;
        }

        protected virtual Expression VisitNode(Expression node) => base.Visit(node);
    }

    /// <summary>Finds the expressions that each lambda expression uses several times.</summary>
    private sealed class SharedExpressionCollector : BoundedExpressionVisitor
    {
        private HashSet<Expression>? _visited;
        private HashSet<Expression>? _shared;

        public Dictionary<LambdaExpression, HashSet<Expression>> SharedExpressions { get; } = [];

        /// <summary>Whether the expression is compiled: no part of it is translated by another query provider than LINQ to objects.</summary>
        public bool IsLinqToObjects { get; private set; } = true;

        /// <summary>Whether the expression contains statements, which a scalar function of the application can use: a value can change between two evaluations.</summary>
        public bool HasStatements { get; private set; }

        protected override Expression VisitNode(Expression node)
        {
            if (node.NodeType is ExpressionType.Extension)
            {
                // The query roots of the other providers are extensions
                IsLinqToObjects = false;
            }
            else if (node.NodeType is ExpressionType.Assign or ExpressionType.Block or ExpressionType.Loop or ExpressionType.Switch or ExpressionType.Try or ExpressionType.Goto or ExpressionType.Label)
            {
                HasStatements = true;
            }

            if (_visited is not null && CanBeStored(node) && !_visited.Add(node))
            {
                _ = _shared!.Add(node);
                return node;
            }

            return base.VisitNode(node);
        }

        protected override Expression VisitConstant(ConstantExpression node)
        {
            if (node.Value is IQueryable and not EnumerableQuery)
            {
                IsLinqToObjects = false;
            }

            return node;
        }

        protected override Expression VisitLambda<T>(Expression<T> node)
        {
            var (visited, shared) = (_visited, _shared);
            (_visited, _shared) = ([], []);
            _ = Visit(node.Body);
            if (_shared.Count > 0)
            {
                SharedExpressions[node] = _shared;
            }

            (_visited, _shared) = (visited, shared);
            return node;
        }

        /// <summary>Whether storing the value saves work: reading a parameter or its members does not.</summary>
        private static bool CanBeStored(Expression node)
        {
            while (true)
            {
                switch (node)
                {
                    case MemberExpression { Expression: { } instance }:
                        node = instance;
                        break;

                    case UnaryExpression { NodeType: ExpressionType.Convert } conversion:
                        node = conversion.Operand;
                        break;

                    case ConstantExpression or ParameterExpression or LambdaExpression or DefaultExpression or MemberExpression:
                    case UnaryExpression { NodeType: ExpressionType.Quote }:
                        return false;

                    default:
                        return node.Type != typeof(void);
                }
            }
        }
    }

    /// <summary>
    /// Stores the shared expressions in variables. An expression is assigned where it is evaluated first, so the evaluation
    /// order and the short-circuits stay the same, and the variable is read where the assignment has always run before.
    /// </summary>
    private sealed class SharedExpressionVisitor(Dictionary<LambdaExpression, HashSet<Expression>> sharedExpressions) : BoundedExpressionVisitor
    {
        // The state of the lambda expression being visited
        private HashSet<Expression>? _shared;
        private Dictionary<Expression, ParameterExpression> _variables = [];

        // The expressions whose variable is assigned at the current position, in the order of their assignment
        private HashSet<Expression> _assigned = [];
        private List<Expression> _assignments = [];

        protected override Expression VisitNode(Expression node)
        {
            if (_shared is null || !_shared.Contains(node))
            {
                return base.VisitNode(node);
            }

            if (_assigned.Contains(node))
            {
                return _variables[node];
            }

            var value = base.VisitNode(node);
            if (!_variables.TryGetValue(node, out var variable))
            {
                variable = Expression.Variable(node.Type, "value");
                _variables.Add(node, variable);
            }

            _assigned.Add(node);
            _assignments.Add(node);
            return Expression.Assign(variable, value);
        }

        protected override Expression VisitLambda<T>(Expression<T> node)
        {
            var (shared, variables, assigned, assignments) = (_shared, _variables, _assigned, _assignments);
            _shared = sharedExpressions.GetValueOrDefault(node);
            (_variables, _assigned, _assignments) = ([], [], []);
            var body = Visit(node.Body);
            if (_variables.Count > 0)
            {
                body = Expression.Block(_variables.Values, body);
            }

            (_shared, _variables, _assigned, _assignments) = (shared, variables, assigned, assignments);
            return node.Update(body, node.Parameters);
        }

        protected override Expression VisitConditional(ConditionalExpression node)
        {
            var (test, whenTrue, whenFalse) = VisitCondition(node.Test);
            var onlyWhenFalse = _assignments[Math.Min(whenTrue, whenFalse)..whenFalse];

            RemoveAssignmentsFrom(whenTrue);
            var ifTrue = Visit(node.IfTrue);

            RemoveAssignmentsFrom(Math.Min(whenTrue, whenFalse));
            foreach (var expression in onlyWhenFalse)
            {
                _assigned.Add(expression);
                _assignments.Add(expression);
            }

            var ifFalse = Visit(node.IfFalse);
            RemoveAssignmentsFrom(Math.Min(whenTrue, whenFalse));
            return node.Update(test, ifTrue, ifFalse);
        }

        protected override Expression VisitBinary(BinaryExpression node)
        {
            if (node.NodeType is ExpressionType.AndAlso or ExpressionType.OrElse && node.Type == typeof(bool))
            {
                var (condition, whenTrue, whenFalse) = VisitShortCircuit(node);
                RemoveAssignmentsFrom(Math.Min(whenTrue, whenFalse));
                return condition;
            }

            if (node.NodeType is ExpressionType.AndAlso or ExpressionType.OrElse or ExpressionType.Coalesce)
            {
                var left = Visit(node.Left);
                var count = _assignments.Count;
                var right = Visit(node.Right);
                RemoveAssignmentsFrom(count);
                return node.Update(left, node.Conversion, right);
            }

            return base.VisitBinary(node);
        }

        /// <summary>Visits a condition.</summary>
        /// <returns>The condition, and the number of items of <see cref="_assignments"/> that are assigned when it is true and when it is false.</returns>
        private (Expression Condition, int WhenTrue, int WhenFalse) VisitCondition(Expression node)
        {
            if (node is BinaryExpression { NodeType: ExpressionType.AndAlso or ExpressionType.OrElse } binary && node.Type == typeof(bool) && _shared?.Contains(node) is not true)
            {
                return VisitShortCircuit(binary);
            }

            var condition = Visit(node);
            return (condition, _assignments.Count, _assignments.Count);
        }

        private (Expression Condition, int WhenTrue, int WhenFalse) VisitShortCircuit(BinaryExpression node)
        {
            var isAnd = node.NodeType is ExpressionType.AndAlso;
            var (left, leftWhenTrue, leftWhenFalse) = VisitCondition(node.Left);
            RemoveAssignmentsFrom(isAnd ? leftWhenTrue : leftWhenFalse);
            var (right, rightWhenTrue, rightWhenFalse) = VisitCondition(node.Right);

            // The right operand does not run when the left one gives the result
            var leftOnly = Math.Min(leftWhenTrue, leftWhenFalse);
            return (node.Update(left, node.Conversion, right), isAnd ? rightWhenTrue : leftOnly, isAnd ? leftOnly : rightWhenFalse);
        }

        private void RemoveAssignmentsFrom(int index)
        {
            for (var i = _assignments.Count - 1; i >= index; i--)
            {
                _ = _assigned.Remove(_assignments[i]);
            }

            if (index < _assignments.Count)
            {
                _assignments.RemoveRange(index, _assignments.Count - index);
            }
        }
    }
}
