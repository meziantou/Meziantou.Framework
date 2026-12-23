namespace Meziantou.Framework.Assertions;

internal readonly struct AsyncCollectionAllPredicateAssertionError<T>(AsyncCollectionSnapshot<T> actualValue, int index, string? actualExpression, string? predicateExpression, string? message = null)
{
    public string? Message { get; } = message;
    public string? ActualExpression { get; } = actualExpression;
    public string? PredicateExpression { get; } = predicateExpression;
    public AsyncCollectionSnapshot<T> ActualValue { get; } = actualValue;
    public int Index { get; } = index;
}
