using System.Collections.Immutable;

namespace Meziantou.Framework.HumanReadable.Utils;

internal static class CollectionUtils
{
    /// <summary>Indicates whether a collection is a default <see cref="ImmutableArray{T}"/> or <see cref="ArraySegment{T}"/>: it has no array, so enumerating it throws.</summary>
    public static bool IsDefault(object value)
    {
        var type = value.GetType();
        if (!type.IsValueType || !type.IsGenericType)
            return false;

        var definition = type.GetGenericTypeDefinition();
        return (definition == typeof(ImmutableArray<>) || definition == typeof(ArraySegment<>)) && value.Equals(Activator.CreateInstance(type));
    }

    /// <summary>
    /// Indicates whether a collection enumerates its items in the order of their hash codes, which changes from one process to the next
    /// for the strings and the types that contain one.
    /// </summary>
    public static bool IsOrderedByHashCode(object value)
    {
        var type = value.GetType();
        if (!type.IsGenericType)
            return false;

        var definition = type.GetGenericTypeDefinition();
        return definition == typeof(ImmutableDictionary<,>)
            || definition == typeof(ImmutableDictionary<,>.Builder)
            || definition == typeof(ImmutableHashSet<>)
            || definition == typeof(ImmutableHashSet<>.Builder);
    }
}
