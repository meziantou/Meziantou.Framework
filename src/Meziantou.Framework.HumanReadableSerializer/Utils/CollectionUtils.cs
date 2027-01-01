using System.Collections;
using System.Collections.Immutable;
using System.Runtime.CompilerServices;

namespace Meziantou.Framework.HumanReadable.Utils;

internal static class CollectionUtils
{
    private static readonly ConditionalWeakTable<Type, CountReader> CountReaders = [];

    /// <summary>Gets the number of items of a collection that knows it, without enumerating the collection.</summary>
    public static bool TryGetCount(object value, out int count)
    {
        if (value is ICollection collection)
        {
            count = collection.Count;
            return true;
        }

        return CountReaders.GetValue(value.GetType(), CreateCountReader).TryGetCount(value, out count);
    }

    // ICollection<T> and IReadOnlyCollection<T> do not inherit from ICollection
    private static CountReader CreateCountReader(Type type)
    {
        foreach (var iface in type.GetInterfaces())
        {
            if (!iface.IsGenericType)
                continue;

            var definition = iface.GetGenericTypeDefinition();
            if (definition == typeof(ICollection<>))
                return (CountReader)Activator.CreateInstance(typeof(CollectionCountReader<>).MakeGenericType(iface.GenericTypeArguments))!;

            if (definition == typeof(IReadOnlyCollection<>))
                return (CountReader)Activator.CreateInstance(typeof(ReadOnlyCollectionCountReader<>).MakeGenericType(iface.GenericTypeArguments))!;
        }

        return new CountReader();
    }

    private class CountReader
    {
        public virtual bool TryGetCount(object value, out int count)
        {
            count = 0;
            return false;
        }
    }

    private sealed class CollectionCountReader<T> : CountReader
    {
        public override bool TryGetCount(object value, out int count)
        {
            count = ((ICollection<T>)value).Count;
            return true;
        }
    }

    private sealed class ReadOnlyCollectionCountReader<T> : CountReader
    {
        public override bool TryGetCount(object value, out int count)
        {
            count = ((IReadOnlyCollection<T>)value).Count;
            return true;
        }
    }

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
