using System.Collections;
using System.Linq.Expressions;

namespace Meziantou.Framework.Tds.QueryEngine;

internal sealed partial class TdsQueryEngineExecutor
{
    /// <summary>
    /// Stops a LINQ to objects query when it is canceled, even when it returns no row. The work of a query is made of the
    /// rows it reads from the sources, including in the subqueries, and of the rows that its joins produce.
    /// </summary>
    [RequiresUnreferencedCode(TdsQueryEngine.RequiresUnreferencedCodeMessage)]
    [RequiresDynamicCode(TdsQueryEngine.RequiresDynamicCodeMessage)]
    private sealed class CancellationVisitor(CancellationToken cancellationToken) : BoundedExpressionVisitor
    {
        protected override Expression VisitConstant(ConstantExpression node)
        {
            if (node.Value is not EnumerableQuery source)
            {
                return node;
            }

            var elementType = ((IQueryable)source).ElementType;
            var rows = Activator.CreateInstance(typeof(CancelableRows<>).MakeGenericType(elementType), source, cancellationToken);
            var query = Activator.CreateInstance(typeof(EnumerableQuery<>).MakeGenericType(elementType), rows);
            return node.Type.IsInstanceOfType(query) ? Expression.Constant(query, node.Type) : node;
        }

        protected override Expression VisitMethodCall(MethodCallExpression node)
        {
            var call = (MethodCallExpression)base.VisitMethodCall(node);
            if (call.Method.DeclaringType != typeof(Queryable))
            {
                return call;
            }

            var resultSelectorIndex = call.Method.Name switch
            {
                nameof(Queryable.Join) or nameof(Queryable.LeftJoin) or nameof(Queryable.RightJoin) or "FullJoin" => 4,
                nameof(Queryable.SelectMany) => 2,
                _ => int.MaxValue,
            };
            if (resultSelectorIndex >= call.Arguments.Count || call.Arguments[resultSelectorIndex] is not UnaryExpression { NodeType: ExpressionType.Quote, Operand: LambdaExpression resultSelector })
            {
                return call;
            }

            var arguments = call.Arguments.ToArray();
            arguments[resultSelectorIndex] = Expression.Quote(Expression.Lambda(resultSelector.Type, new CancelableExpression(resultSelector.Body, cancellationToken), resultSelector.Parameters));
            return call.Update(call.Object, arguments);
        }
    }

    /// <summary>The rows of a source. The enumeration throws when the query is canceled.</summary>
    private sealed class CancelableRows<T>(IEnumerable<T> rows, CancellationToken cancellationToken) : IEnumerable<T>
    {
        public IEnumerator<T> GetEnumerator()
        {
            foreach (var row in rows)
            {
                cancellationToken.ThrowIfCancellationRequested();
                yield return row;
            }
        }

        IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();

        // Shown in the text of the translated queries
        public override string? ToString() => rows.ToString();
    }

    /// <summary>An expression that throws when the query is canceled, before it evaluates its operand. The text of the query only shows the operand.</summary>
    private sealed class CancelableExpression(Expression operand, CancellationToken cancellationToken) : Expression
    {
        public override ExpressionType NodeType => ExpressionType.Extension;

        public override Type Type => operand.Type;

        public override bool CanReduce => true;

        public override Expression Reduce()
        {
            Action throwIfCanceled = cancellationToken.ThrowIfCancellationRequested;
            return Block(Invoke(Constant(throwIfCanceled)), operand);
        }

        protected override Expression VisitChildren(ExpressionVisitor visitor)
        {
            var newOperand = visitor.Visit(operand);
            return newOperand == operand ? this : new CancelableExpression(newOperand, cancellationToken);
        }

        public override string ToString() => operand.ToString();
    }
}
