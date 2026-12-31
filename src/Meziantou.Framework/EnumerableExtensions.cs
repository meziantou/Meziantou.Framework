using System.Collections.ObjectModel;

namespace Meziantou.Framework;

public static partial class EnumerableExtensions
{
    /// <summary>Allow to use the foreach keyword with an IEnumerator</summary>
    public static IEnumerator<T> GetEnumerator<T>(this IEnumerator<T> enumerator) => enumerator;

    /// <summary>Allow to use the foreach keyword with an IAsyncEnumerator</summary>
    public static IAsyncEnumerator<T> GetAsyncEnumerator<T>(this IAsyncEnumerator<T> enumerator) => enumerator;

    public static void AddRange<T>(this ICollection<T> collection, params T[] items)
    {
        ArgumentNullException.ThrowIfNull(collection);

        ArgumentNullException.ThrowIfNull(items);

        foreach (var item in items)
        {
            collection.Add(item);
        }
    }

    public static void AddRange<T>(this ICollection<T> collection, IEnumerable<T>? items)
    {
        ArgumentNullException.ThrowIfNull(collection);

        if (items is not null)
        {
            foreach (var item in items)
            {
                collection.Add(item);
            }
        }
    }

    /// <summary>Removes the items that match the predicate, which is called once for each item, in the order of the collection.</summary>
    /// <remarks>
    /// The items that match are removed from an <see cref="IList{T}"/>, a <see cref="LinkedList{T}"/> or a <see cref="Collections.SortedList{T}"/>, even when other items are equal to them.
    /// For another collection, the method calls <see cref="ICollection{T}.Remove(T)"/> for each item that matches: when it contains equal items, the collection chooses which one it removes.
    /// </remarks>
    public static void RemoveAll<T>(this ICollection<T> collection, Predicate<T> match)
    {
        ArgumentNullException.ThrowIfNull(collection);

        ArgumentNullException.ThrowIfNull(match);

        if (collection is List<T> list)
        {
            list.RemoveAll(match);
        }
        else if (collection is IList<T> indexedCollection)
        {
            RemoveAllByIndex(indexedCollection, match);
        }
        else if (collection is LinkedList<T> linkedList)
        {
            RemoveAllNodes(linkedList, match);
        }
        else if (collection is Collections.SortedList<T> sortedList)
        {
            // From the end, so the indexes of the other items to remove do not change
            var indexes = GetMatchingIndexes(sortedList, match);
            for (var i = indexes.Count - 1; i >= 0; i--)
            {
                sortedList.RemoveAt(indexes[i]);
            }
        }
        else
        {
            var itemsToRemove = collection.Where(item => match(item)).ToArray();
            foreach (var item in itemsToRemove)
            {
                collection.Remove(item);
            }
        }
    }

    private static List<int> GetMatchingIndexes<T>(ICollection<T> collection, Predicate<T> match)
    {
        var indexes = new List<int>();
        var index = 0;
        foreach (var item in collection)
        {
            if (match(item))
            {
                indexes.Add(index);
            }

            index++;
        }

        return indexes;
    }

    private static void RemoveAllNodes<T>(LinkedList<T> list, Predicate<T> match)
    {
        // The enumerator throws when the predicate changes the list
        var nodes = new List<LinkedListNode<T>>();
        var node = list.First;
        foreach (var item in list)
        {
            if (match(item))
            {
                nodes.Add(node!);
            }

            node = node!.Next;
        }

        foreach (var nodeToRemove in nodes)
        {
            list.Remove(nodeToRemove);
        }
    }

    // Remove(item) would remove the first item that is equal to the one that matches, which can be another one
    private static void RemoveAllByIndex<T>(IList<T> list, Predicate<T> match)
    {
        var indexes = GetMatchingIndexes(list, match);
        if (indexes.Count is 0)
            return;

        // RemoveAt moves the next items, so removing many items takes a quadratic time. A Collection<T> does not notify its
        // changes, unlike its derived types, so the kept items can be moved once, and the end of the list removed.
        if (list.GetType() == typeof(Collection<T>))
        {
            var count = list.Count;
            var destination = indexes[0];
            var nextRemovedIndex = 0;
            for (var source = destination; source < count; source++)
            {
                if (nextRemovedIndex < indexes.Count && indexes[nextRemovedIndex] == source)
                {
                    nextRemovedIndex++;
                    continue;
                }

                list[destination] = list[source];
                destination++;
            }

            for (var i = count - 1; i >= destination; i--)
            {
                list.RemoveAt(i);
            }

            return;
        }

        // From the end, so the indexes of the other items to remove do not change, and fewer items are moved
        for (var i = indexes.Count - 1; i >= 0; i--)
        {
            list.RemoveAt(indexes[i]);
        }
    }

    public static void Replace<T>(this IList<T> list, T oldItem, T newItem)
    {
        ArgumentNullException.ThrowIfNull(list);

        var index = list.IndexOf(oldItem);
        if (index < 0)
            throw new ArgumentOutOfRangeException(nameof(oldItem));

        list[index] = newItem;
    }

    public static void AddOrReplace<T>(this IList<T> list, T? oldItem, T newItem)
    {
        ArgumentNullException.ThrowIfNull(list);

        var index = list.IndexOf(oldItem!);
        if (index < 0)
        {
            list.Add(newItem);
        }
        else
        {
            list[index] = newItem;
        }
    }

    public static IEnumerable<T> WhereNotNull<T>(this IEnumerable<T?> items)
        where T : struct
    {
        foreach (var item in items)
        {
            if (item.HasValue)
                yield return item.GetValueOrDefault();
        }
    }

    public static IEnumerable<T> WhereNotNull<T>(this IEnumerable<T?> source)
        where T : class
    {
        ArgumentNullException.ThrowIfNull(source);

        return source.Where(item => item is not null)!;
    }

    public static IEnumerable<string> WhereNotNullOrEmpty(this IEnumerable<string?> source)
    {
        ArgumentNullException.ThrowIfNull(source);

        return source.Where(item => !string.IsNullOrEmpty(item))!;
    }

    public static IEnumerable<string> WhereNotNullOrWhiteSpace(this IEnumerable<string?> source)
    {
        ArgumentNullException.ThrowIfNull(source);

        return source.Where(item => !string.IsNullOrWhiteSpace(item))!;
    }

    public static bool IsDistinctBy<TSource, TKey>(this IEnumerable<TSource> source, Func<TSource, TKey> keySelector)
    {
        ArgumentNullException.ThrowIfNull(source);

        ArgumentNullException.ThrowIfNull(keySelector);

        return IsDistinctBy(source, keySelector, EqualityComparer<TKey>.Default);
    }

    public static bool IsDistinctBy<TSource, TKey>(this IEnumerable<TSource> source, Func<TSource, TKey> keySelector, IEqualityComparer<TKey>? comparer)
    {
        ArgumentNullException.ThrowIfNull(source);

        ArgumentNullException.ThrowIfNull(keySelector);

        var hash = new HashSet<TKey>(comparer);
        foreach (var item in source)
        {
            if (!hash.Add(keySelector(item)))
                return false;
        }

        return true;
    }

    public static bool IsDistinct<TSource>(this IEnumerable<TSource> source)
    {
        ArgumentNullException.ThrowIfNull(source);

        return IsDistinct(source, EqualityComparer<TSource>.Default);
    }

    public static bool IsDistinct<TSource>(this IEnumerable<TSource> source, IEqualityComparer<TSource>? comparer)
    {
        ArgumentNullException.ThrowIfNull(source);

        var hash = new HashSet<TSource>(comparer);
        foreach (var item in source)
        {
            if (!hash.Add(item))
                return false;
        }

        return true;
    }

    public static int IndexOf<T>(this IEnumerable<T> list, T value)
    {
        ArgumentNullException.ThrowIfNull(list);

        return list.IndexOf(value, comparer: null);
    }

    public static int IndexOf<T>(this IEnumerable<T> list, T value, IEqualityComparer<T>? comparer)
    {
        ArgumentNullException.ThrowIfNull(list);

        if (comparer is null || ReferenceEquals(comparer, EqualityComparer<T>.Default))
        {
            // These searches are vectorized. IList<T>.IndexOf is not used for the other types, as it can use another comparer.
            if (list is T[] array)
                return Array.IndexOf(array, value);

            if (list.GetType() == typeof(List<T>))
                return ((List<T>)list).IndexOf(value);
        }

        comparer ??= EqualityComparer<T>.Default;
        var index = 0;
        foreach (var item in list)
        {
            if (comparer.Equals(item, value))
                return index;

            index++;
        }

        return -1;
    }

    public static long LongIndexOf<T>(this IEnumerable<T> list, T value) where T : IEquatable<T>
    {
        return list.LongIndexOf(value, EqualityComparer<T>.Default);
    }

    public static long LongIndexOf<T>(this IEnumerable<T> list, T value, IEqualityComparer<T>? comparer)
    {
        ArgumentNullException.ThrowIfNull(list);

        comparer ??= EqualityComparer<T>.Default;
        var index = 0L;
        foreach (var item in list)
        {
            if (comparer.Equals(item, value))
                return index;

            checked
            {
                index++;
            }
        }

        return -1L;
    }

    public static bool ContainsIgnoreCase(this IEnumerable<string> str, string value)
    {
        ArgumentNullException.ThrowIfNull(str);

        return str.Contains(value, StringComparer.OrdinalIgnoreCase);
    }

    public static void EnumerateAll<TSource>(this IEnumerable<TSource> source)
    {
        ArgumentNullException.ThrowIfNull(source);

        using var enumerator = source.GetEnumerator();
        while (enumerator.MoveNext())
        {
        }
    }

    public static IEnumerable<T> EmptyIfNull<T>(this IEnumerable<T>? items)
    {
        if (items is null)
            return Enumerable.Empty<T>();

        return items;
    }

    public static void ForEach<TSource>(this IEnumerable<TSource> source, Action<TSource> action)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(action);

        foreach (var item in source)
        {
            action(item);
        }
    }

    public static void ForEach<TSource>(this IEnumerable<TSource> source, Action<TSource, int> action)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(action);

        var index = 0;
        foreach (var item in source)
        {
            action(item, index);
            checked
            {
                index++;
            }
        }
    }

    public static TimeSpan Sum(this IEnumerable<TimeSpan> enumerable)
    {
        ArgumentNullException.ThrowIfNull(enumerable);

        var result = TimeSpan.Zero;
        foreach (var item in enumerable)
        {
            result += item;
        }

        return result;
    }

    public static TimeSpan Average(this IEnumerable<TimeSpan> enumerable)
    {
        ArgumentNullException.ThrowIfNull(enumerable);

        var result = 0L;
        var count = 0;
        foreach (var item in enumerable)
        {
            checked
            {
                // The sum is what can realistically overflow, so it is the part that must be checked
                result += item.Ticks;
                count++;
            }
        }

        if (count is 0)
            throw new InvalidOperationException("Sequence contains no elements");

        return TimeSpan.FromTicks(result / count);
    }

    /// <summary>Ensure the enumerable instance is enumerated only once.</summary>
    public static IEnumerable<T> AsEnumerableOnce<T>(this IEnumerable<T> enumerable)
    {
        return new EnumerableOnce<T>(enumerable);
    }

    public static IEnumerable<T> ToOnlyEnumerable<T>(this IEnumerable<T> enumerable)
    {
        ArgumentNullException.ThrowIfNull(enumerable);

        return ToOnlyEnumerableImpl(enumerable);

        static IEnumerable<T> ToOnlyEnumerableImpl(IEnumerable<T> enumerable)
        {
            foreach (var item in enumerable)
                yield return item;
        }
    }

    public static ReadOnlyCollection<T> ToReadOnlyCollection<T>(this IEnumerable<T> source)
    {
        ArgumentNullException.ThrowIfNull(source);

        return new ReadOnlyCollection<T>(source.ToList());
    }

    public static ICollection<T> ToCollection<T>(this IEnumerable<T> sequence)
    {
        ArgumentNullException.ThrowIfNull(sequence);

        return sequence is ICollection<T> collection ? collection : sequence.ToList();
    }

    public static async Task<List<T>> ToListAsync<T>(this Task<IEnumerable<T>> task)
    {
        ArgumentNullException.ThrowIfNull(task);

        var result = await task.ConfigureAwait(false);
        return result.ToList();
    }

    public static async Task<T[]> ToArrayAsync<T>(this Task<IEnumerable<T>> task)
    {
        ArgumentNullException.ThrowIfNull(task);

        var result = await task.ConfigureAwait(false);
        return result.ToArray();
    }

    private sealed class EnumerableOnce<TSource> : IEnumerable<TSource>
    {
        private readonly IEnumerable<TSource> _source;
        private bool _enumerated;

        public EnumerableOnce(IEnumerable<TSource> source) => _source = source;

        public IEnumerator<TSource> GetEnumerator()
        {
            if (_enumerated)
                throw new InvalidOperationException("The source is already enumerated");

            _enumerated = true;
            return _source.GetEnumerator();
        }

        System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator() => GetEnumerator();
    }
}
