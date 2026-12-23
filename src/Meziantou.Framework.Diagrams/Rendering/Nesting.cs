namespace Meziantou.Framework.Diagrams.Rendering;

/// <summary>The limits of the content nested in itself: groups, trees and expressions.</summary>
internal static class Nesting
{
    /// <summary>The number of levels of nested groups that have a frame; the content of the deeper groups is drawn in the last one.</summary>
    public const int MaxGroupDepth = 64;

    /// <summary>The number of levels of a tree. A deeper tree cannot be drawn: without its last levels, it would look complete.</summary>
    public const int MaxTreeDepth = 256;

    /// <summary>The number of items of a tree that can list the same item several times, which multiplies the items at each level.</summary>
    public const int MaxItems = 100_000;

    /// <summary>Enumerates what is nested in an item, at any depth, parents first, each item once.</summary>
    public static IEnumerable<T> Descendants<T>(T item, Func<T, IEnumerable<T>> getChildren)
        where T : class
    {
        var visited = new HashSet<T>(ReferenceEqualityComparer.Instance) { item };
        var stack = new Stack<T>(getChildren(item).Reverse());
        while (stack.Count > 0)
        {
            var descendant = stack.Pop();
            if (!visited.Add(descendant))
                continue;

            yield return descendant;
            foreach (var child in getChildren(descendant).Reverse())
            {
                stack.Push(child);
            }
        }
    }

    public static InvalidOperationException CreateTooDeepException(string item) => new($"The diagram cannot be drawn: it has more than {MaxTreeDepth} levels of nested {item}.");

    public static InvalidOperationException CreateTooManyItemsException(string item) => new($"The diagram cannot be drawn: it has more than {MaxItems} {item}, counting the ones listed at several places once per place.");
}
