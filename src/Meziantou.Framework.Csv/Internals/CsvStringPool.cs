using System.Numerics;
using System.Runtime.InteropServices;

namespace Meziantou.Framework.Csv.Internals;

/// <summary>Reuses the strings of short values. Not thread-safe: each reader has its own pool.</summary>
/// <remarks>
/// The values of a column often repeat the value of the previous record: the last string of each column is compared first, without hashing the value.
/// The other strings are in a hash table that only grows. Its hash is fast but not randomized: a lookup that collides too many times creates a new string
/// instead of searching further, so crafted data can only disable the pool, not make it slow.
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
    private int[] _buckets = new int[InitialCapacity]; // Index of the first entry of the bucket, plus one: 0 is an empty bucket
    private Entry[] _entries = new Entry[InitialCapacity];
    private int _count;
    private string?[] _lastValues = [];

    public CsvStringPool(int maxLength)
    {
        _maxLength = maxLength;
    }

    public int MaxLength => _maxLength;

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

        var result = GetOrAddCore(value);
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

    private string GetOrAddCore(ReadOnlySpan<char> value)
    {
        var hash = GetHashCode(value);
        var buckets = _buckets;
        var entries = _entries;
        var bucketIndex = (int)(hash & (uint)(buckets.Length - 1));
        var index = buckets[bucketIndex] - 1;
        var collisions = 0;
        while ((uint)index < (uint)entries.Length)
        {
            ref var entry = ref entries[index];
            if (entry.HashCode == hash && value.SequenceEqual(entry.Value))
                return entry.Value;

            if (++collisions > MaxCollisions)
                return new string(value);

            index = entry.Next;
        }

        var result = new string(value);
        var count = _count;
        if (count >= MaxCount)
            return result;

        if (count == entries.Length)
        {
            Resize();
            buckets = _buckets;
            entries = _entries;
            bucketIndex = (int)(hash & (uint)(buckets.Length - 1));
        }

        entries[count] = new Entry(hash, buckets[bucketIndex] - 1, result);
        buckets[bucketIndex] = count + 1;
        _count = count + 1;
        return result;
    }

    private void Resize()
    {
        var size = _entries.Length * 2;
        var entries = new Entry[size];
        Array.Copy(_entries, entries, _count);

        var buckets = new int[size];
        for (var i = 0; i < _count; i++)
        {
            ref var entry = ref entries[i];
            var bucketIndex = (int)(entry.HashCode & (uint)(size - 1));
            entry.Next = buckets[bucketIndex] - 1;
            buckets[bucketIndex] = i + 1;
        }

        _entries = entries;
        _buckets = buckets;
    }

    // Reads 4 characters at a time. The values are short (see MaxMaxLength), so a simple multiplicative hash is enough
    private static uint GetHashCode(ReadOnlySpan<char> value)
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

    private struct Entry(uint hashCode, int next, string value)
    {
        public readonly uint HashCode = hashCode;
        public int Next = next;
        public readonly string Value = value;
    }
}
