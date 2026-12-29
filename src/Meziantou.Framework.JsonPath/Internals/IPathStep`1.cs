namespace Meziantou.Framework.Json.Internals;

/// <summary>A step of a location, that can move to the steps before it. It is implemented by structures, so that rendering a path does not allocate.</summary>
internal interface IPathStep<TSelf>
    where TSelf : struct, IPathStep<TSelf>
{
    /// <summary>Gets the member name, or <see langword="null"/> when the step is an array index.</summary>
    string? Name { get; }

    long Index { get; }

    /// <summary>Moves to the previous step.</summary>
    /// <returns><see langword="false"/> when there is none.</returns>
    bool TryMoveToParent();
}
