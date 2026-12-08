using System.Numerics;
using System.Runtime.InteropServices;

namespace Meziantou.Framework.Csv.Internals;

/// <summary>Reuses the strings of short values. A pool is used by one thread; the pools created by <see cref="CreateShared"/> share their strings.</summary>
/// <remarks>
/// <para>
/// The values of a column often repeat the value of the previous record: the last string of each column is compared first, without hashing the value.
/// The other strings are in a hash table that only grows. Its hash is fast but not randomized: a lookup that collides too many times creates a new string
/// instead of searching further, so crafted data can only disable the pool, not make it slow.
/// </para>
/// <para>
/// The hash table is thread-safe, so that the threads of a parallel deserialization share their strings: a lookup does not lock, and a new string is
/// added under a lock (at most <see cref="MaxCount"/> times).
/// </para>
/// </remarks>
internal sealed class CsvStringPool
{
    public const int DefaultMaxLength = 32;
    public const int MaxMaxLength = 1024;

    private const int MaxCount = 4096;
    private const int InitialCapacity = 64;
    private const int MaxCollisions = 8;

    // The columns after this one do not remember their last value: the array stays small for data with many columns
    private const int MaxLastValueColumns = 256;

    private readonly int _maxLength;
    private readonly StringTable _table;
    private string?[] _lastValues = [];

    public CsvStringPool(int maxLength)
        : this(maxLength, new StringTable())
    {
    }

    private CsvStringPool(int maxLength, StringTable table)
    {
        _maxLength = maxLength;
        _table = table;
    }

    public int MaxLength => _maxLength;

    /// <summary>Creates a pool for another thread, which shares the strings of this pool.</summary>
    public CsvStringPool CreateShared() => new(_maxLength, _table);

    public string GetOrAdd(ReadOnlySpan<char> value) => GetOrAdd(value, columnIndex: -1);

    public string GetOrAdd(ReadOnlySpan<char> value, int columnIndex)
    {
        if (value.IsEmpty)
            return "";

        if (value.Length > _maxLength)
            return new string(value);

        var lastValues = _lastValues;
        if ((uint)columnIndex < (uint)lastValues.Length && lastValues[columnIndex] is { } last && value.SequenceEqual(last))
            return last;

        var result = _table.GetOrAdd(value);
        if ((uint)columnIndex < MaxLastValueColumns)
        {
            if ((uint)columnIndex >= (uint)lastValues.Length)
            {
                lastValues = GrowLastValues(columnIndex);
            }

            lastValues[columnIndex] = result;
        }

        return result;
    }

    private string?[] GrowLastValues(int columnIndex)
    {
        var lastValues = _lastValues;
        Array.Resize(ref lastValues, Math.Min(MaxLastValueColumns, Math.Max(columnIndex + 1, lastValues.Length * 2)));
        _lastValues = lastValues;
        return lastValues;
    }

    // Reads 4 characters at a time. The values are short (see MaxMaxLength), so a simple multiplicative hash is enough
    private static uint ComputeHash(ReadOnlySpan<char> value)
    {
        const ulong Multiplier = 0x9E3779B97F4A7C15;

        var hash = (ulong)value.Length * Multiplier;
        var blocks = unsafe(MemoryMarshal.Cast<char, ulong>(value));
        foreach (var block in blocks)
        {
            hash = (BitOperations.RotateLeft(hash, 23) ^ block) * Multiplier;
        }

        for (var i = blocks.Length * 4; i < value.Length; i++)
        {
            hash = (BitOperations.RotateLeft(hash, 23) ^ value[i]) * Multiplier;
        }

        return (uint)(hash ^ (hash >> 29) ^ (hash >> 47));
    }

    /// <summary>The strings of the pools that share them.</summary>
    /// <remarks>
    /// An entry is written before the bucket that points to it, and a bucket is read before its entries: a lookup on another thread sees the entries
    /// whole. The entries are never changed once added; a larger table is filled, then replaces the previous one, which the lookups that already have it
    /// can still read.
    /// </remarks>
    private sealed class StringTable
    {
        private readonly Lock _lock = new();
        private Table _table = new(InitialCapacity);
        private int _count;

        public string GetOrAdd(ReadOnlySpan<char> value)
        {
            var hash = ComputeHash(value);
            var result = Find(Volatile.Read(ref _table), value, hash, out var full);
            if (result is not null)
                return result;

            // The table is full, or the value collides too much
            if (full || Volatile.Read(ref _count) >= MaxCount)
                return new string(value);

            return Add(value, hash);
        }

        private string Add(ReadOnlySpan<char> value, uint hash)
        {
            lock (_lock)
            {
                // Another thread may have added the value since the lookup
                var table = _table;
                var result = Find(table, value, hash, out var full);
                if (result is not null)
                    return result;

                result = new string(value);
                var count = _count;
                if (full || count >= MaxCount)
                    return result;

                if (count == table.Entries.Length)
                {
                    table = table.Resize(count);
                }

                var bucketIndex = (int)(hash & (uint)(table.Buckets.Length - 1));
                table.Entries[count] = new Entry(hash, table.Buckets[bucketIndex] - 1, result);
                Volatile.Write(ref table.Buckets[bucketIndex], count + 1);
                Volatile.Write(ref _table, table);
                Volatile.Write(ref _count, count + 1);
                return result;
            }
        }

        // Returns null when the value is not in the table; full is true when the lookup collides too many times to add the value
        private static string? Find(Table table, ReadOnlySpan<char> value, uint hash, out bool full)
        {
            var buckets = table.Buckets;
            var entries = table.Entries;
            var index = Volatile.Read(ref buckets[(int)(hash & (uint)(buckets.Length - 1))]) - 1;
            var collisions = 0;
            while ((uint)index < (uint)entries.Length)
            {
                ref readonly var entry = ref entries[index];
                if (entry.HashCode == hash && value.SequenceEqual(entry.Value))
                {
                    full = false;
                    return entry.Value;
                }

                if (++collisions > MaxCollisions)
                {
                    full = true;
                    return null;
                }

                index = entry.Next;
            }

            full = false;
            return null;
        }
    }

    private sealed class Table(int capacity)
    {
        public int[] Buckets { get; } = new int[capacity]; // Index of the first entry of the bucket, plus one: 0 is an empty bucket

        public Entry[] Entries { get; } = new Entry[capacity];

        // A table twice as large, with the first count entries of this one
        public Table Resize(int count)
        {
            var result = new Table(Entries.Length * 2);
            var buckets = result.Buckets;
            var entries = result.Entries;
            for (var i = 0; i < count; i++)
            {
                var entry = Entries[i];
                var bucketIndex = (int)(entry.HashCode & (uint)(buckets.Length - 1));
                entries[i] = new Entry(entry.HashCode, buckets[bucketIndex] - 1, entry.Value);
                buckets[bucketIndex] = i + 1;
            }

            return result;
        }
    }

    private readonly struct Entry(uint hashCode, int next, string value)
    {
        public readonly uint HashCode = hashCode;
        public readonly int Next = next;
        public readonly string Value = value;
    }
}
