using System.Collections;

namespace Meziantou.Framework.CodeDom;

/// <summary>Represents a statement containing a collection of expressions.</summary>
public class ExpressionCollectionStatement : Statement, IEnumerable<Expression>
{
    private readonly List<Expression> _expressions = [];

    public ExpressionCollectionStatement()
    {
    }

    public ExpressionCollectionStatement(params Expression[] expressions)
    {
        foreach (var expression in expressions)
        {
            Add(expression);
        }
    }

    public IEnumerator<Expression> GetEnumerator()
    {
        return _expressions.GetEnumerator();
    }

    IEnumerator IEnumerable.GetEnumerator()
    {
        return ((IEnumerable)_expressions).GetEnumerator();
    }

    public void Add(Expression item)
    {
        ArgumentNullException.ThrowIfNull(item);
        ThrowIfCannotContain(item);

        _expressions.Add(item);
        Hold(item);
    }

    public void Clear()
    {
        foreach (var statement in _expressions)
        {
            Release(statement);
        }

        _expressions.Clear();
    }

    public bool Contains(Expression item)
    {
        return _expressions.Contains(item);
    }

    public void CopyTo(Expression[] array, int arrayIndex)
    {
        _expressions.CopyTo(array, arrayIndex);
    }

    public bool Remove(Expression item)
    {
        // The removed item can be another object that is equal to the argument
        var index = _expressions.IndexOf(item);
        if (index < 0)
            return false;

        RemoveAt(index);
        return true;
    }

    public int Count => _expressions.Count;

    public bool IsReadOnly => ((IList<Expression>)_expressions).IsReadOnly;

    public int IndexOf(Expression item)
    {
        return _expressions.IndexOf(item);
    }

    public void Insert(int index, Expression item)
    {
        ArgumentNullException.ThrowIfNull(item);
        ThrowIfCannotContain(item);

        _expressions.Insert(index, item);
        Hold(item);
    }

    public void RemoveAt(int index)
    {
        var item = _expressions[index];
        _expressions.RemoveAt(index);
        Release(item);
    }

    public Expression this[int index]
    {
        get => _expressions[index];
        set
        {
            ArgumentNullException.ThrowIfNull(value);

            var item = _expressions[index];
            if (ReferenceEquals(item, value))
                return;

            ThrowIfCannotContain(value);
            Release(item);
            _expressions[index] = value;
            Hold(value);
        }
    }

    public static implicit operator ExpressionCollectionStatement(Expression expression) => [expression];
}
