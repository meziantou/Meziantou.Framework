using System.Runtime.CompilerServices;

namespace Meziantou.Framework.Csv.Internals;

/// <summary>Collects items in segments, then copies them once to a list of the exact size.</summary>
/// <remarks>
/// <para>
/// A <see cref="List{T}"/> that grows copies its items to an array twice larger: from 10,625 references, the array is on the large object heap. Each
/// of these arrays counts toward the budget of the large object heap, whose exhaustion starts a gen2 collection, which marks every record read so
/// far. Collecting the 10,000 records of a file in segments, then copying them to a list, was 4 times faster than adding them to a list.
/// </para>
/// <para>
/// The segments double until 64 KB, below the large object heap. Once the items fill 1 MB, the next segments are 256 KB: they are on the large object
/// heap, but each one is allocated once and never copied, while the smaller segments are copied by the collections that promote them to gen1, then to
/// gen2, as the records they reference. Reading 1,000,000 records was 5% faster with segments of 256 KB than with segments of 64 KB, and 7% faster
/// when converting them on 24 threads; reading 50,000 records was 7% slower with segments of 256 KB from the start.
/// </para>
/// </remarks>
internal sealed class SegmentedListBuilder<T>
{
    private const int MinSegmentLength = 16;

    private static readonly int SmallSegmentLength = Math.Max(MinSegmentLength, 64 * 1024 / Unsafe.SizeOf<T>());
    private static readonly int LargeSegmentLength = Math.Max(MinSegmentLength, 256 * 1024 / Unsafe.SizeOf<T>());
    private static readonly int LargeSegmentThreshold = 4 * LargeSegmentLength; // The number of items from which the segments are large

    private List<T[]>? _segments;
    private T[] _current = [];
    private int _currentCount;
    private int _count;

    public int Count => _count;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void Add(T item)
    {
        var current = _current;
        var index = _currentCount;
        if ((uint)index < (uint)current.Length)
        {
            current[index] = item;
            _currentCount = index + 1;
            _count++;
            return;
        }

        AddToNewSegment(item);
    }

    // Copies the items at once: the parallel deserialization adds the objects of a batch
    public void AddRange(ReadOnlySpan<T> items)
    {
        while (!items.IsEmpty)
        {
            if (_currentCount == _current.Length)
            {
                AddSegment();
            }

            var length = Math.Min(items.Length, _current.Length - _currentCount);
            items[..length].CopyTo(_current.AsSpan(_currentCount));
            _currentCount += length;
            _count += length;
            items = items[length..];
        }
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private void AddToNewSegment(T item)
    {
        AddSegment();
        _current[0] = item;
        _currentCount = 1;
        _count++;
    }

    private void AddSegment()
    {
        if (_current.Length > 0)
        {
            (_segments ??= []).Add(_current);
        }

        // The segments double the capacity, as a list does, until they reach the maximum length
        var maxLength = _count < LargeSegmentThreshold ? SmallSegmentLength : LargeSegmentLength;
        _current = new T[Math.Clamp(_count, MinSegmentLength, maxLength)];
        _currentCount = 0;
    }

    public List<T> ToList()
    {
        var result = new List<T>(_count);
        if (_segments is not null)
        {
            foreach (var segment in _segments)
            {
                result.AddRange(segment.AsSpan());
            }
        }

        result.AddRange(_current.AsSpan(0, _currentCount));
        return result;
    }
}
