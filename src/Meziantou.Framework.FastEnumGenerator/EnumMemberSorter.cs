namespace Meziantou.Framework.FastEnumGenerator;

/// <summary>
/// Sorts the members of an enum by value, in the order of <see cref="System.Enum"/>.
/// </summary>
/// <remarks>
/// The runtime uses <c>Array.Sort(values, names)</c>, which is not stable, unless the members are already sorted. The
/// order of the members that have the same value, and so the name of such a value, depends on the algorithm. The generator
/// may run on another runtime than the project, so it cannot rely on its own <c>Array.Sort</c>: this is a copy of the
/// introspective sort of .NET.
/// </remarks>
internal static class EnumMemberSorter
{
    private const int InsertionSortThreshold = 16;

    public static void Sort<T>(ulong[] keys, T[] items)
    {
        if (IsSorted(keys))
            return;

        var log2 = 0;
        for (var length = keys.Length; length > 1; length >>= 1)
        {
            log2++;
        }

        IntroSort(keys, items, start: 0, keys.Length, depthLimit: 2 * (log2 + 1));
    }

    private static bool IsSorted(ulong[] keys)
    {
        for (var i = 1; i < keys.Length; i++)
        {
            if (keys[i - 1] > keys[i])
                return false;
        }

        return true;
    }

    private static void IntroSort<T>(ulong[] keys, T[] items, int start, int length, int depthLimit)
    {
        while (length > 1)
        {
            if (length <= InsertionSortThreshold)
            {
                switch (length)
                {
                    case 2:
                        SwapIfGreater(keys, items, start, start + 1);
                        break;

                    case 3:
                        SwapIfGreater(keys, items, start, start + 1);
                        SwapIfGreater(keys, items, start, start + 2);
                        SwapIfGreater(keys, items, start + 1, start + 2);
                        break;

                    default:
                        InsertionSort(keys, items, start, length);
                        break;
                }

                return;
            }

            if (depthLimit == 0)
            {
                HeapSort(keys, items, start, length);
                return;
            }

            depthLimit--;
            var pivot = PickPivotAndPartition(keys, items, start, length);
            IntroSort(keys, items, start + pivot + 1, length - pivot - 1, depthLimit);
            length = pivot;
        }
    }

    private static int PickPivotAndPartition<T>(ulong[] keys, T[] items, int start, int length)
    {
        var last = start + length - 1;
        var middle = start + ((length - 1) >> 1);
        SwapIfGreater(keys, items, start, middle);
        SwapIfGreater(keys, items, start, last);
        SwapIfGreater(keys, items, middle, last);

        var pivot = keys[middle];
        Swap(keys, items, middle, last - 1);

        var left = start;
        var right = last - 1;
        while (left < right)
        {
            do
            {
                left++;
            }
            while (left < last - 1 && pivot > keys[left]);

            do
            {
                right--;
            }
            while (right > start && pivot < keys[right]);

            if (left >= right)
                break;

            Swap(keys, items, left, right);
        }

        if (left != last - 1)
        {
            Swap(keys, items, left, last - 1);
        }

        return left - start;
    }

    private static void HeapSort<T>(ulong[] keys, T[] items, int start, int length)
    {
        for (var i = length >> 1; i >= 1; i--)
        {
            DownHeap(keys, items, i, length, start);
        }

        for (var i = length; i > 1; i--)
        {
            Swap(keys, items, start, start + i - 1);
            DownHeap(keys, items, 1, i - 1, start);
        }
    }

    private static void DownHeap<T>(ulong[] keys, T[] items, int index, int length, int start)
    {
        var key = keys[start + index - 1];
        var item = items[start + index - 1];
        while (index <= length >> 1)
        {
            var child = 2 * index;
            if (child < length && keys[start + child - 1] < keys[start + child])
            {
                child++;
            }

            if (key >= keys[start + child - 1])
                break;

            keys[start + index - 1] = keys[start + child - 1];
            items[start + index - 1] = items[start + child - 1];
            index = child;
        }

        keys[start + index - 1] = key;
        items[start + index - 1] = item;
    }

    private static void InsertionSort<T>(ulong[] keys, T[] items, int start, int length)
    {
        for (var i = start; i < start + length - 1; i++)
        {
            var key = keys[i + 1];
            var item = items[i + 1];
            var j = i;
            while (j >= start && key < keys[j])
            {
                keys[j + 1] = keys[j];
                items[j + 1] = items[j];
                j--;
            }

            keys[j + 1] = key;
            items[j + 1] = item;
        }
    }

    private static void SwapIfGreater<T>(ulong[] keys, T[] items, int i, int j)
    {
        if (keys[i] > keys[j])
        {
            Swap(keys, items, i, j);
        }
    }

    private static void Swap<T>(ulong[] keys, T[] items, int i, int j)
    {
        (keys[i], keys[j]) = (keys[j], keys[i]);
        (items[i], items[j]) = (items[j], items[i]);
    }
}
