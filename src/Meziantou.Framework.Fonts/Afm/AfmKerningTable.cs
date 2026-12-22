using System.Collections.ObjectModel;

namespace Meziantou.Framework.Fonts;

/// <summary>The kerning pairs of a writing direction of an AFM file, found by the names or by the codes of their characters.</summary>
/// <remarks>
/// A file can have millions of pairs. The indexes are hash tables that hold the positions of the pairs only, eight bytes
/// per pair: the keys and the vectors are those of the pairs. The hashes have the random seed of the process, so that
/// names or codes chosen to collide cannot make every lookup walk all the pairs.
/// </remarks>
internal sealed class AfmKerningTable
{
    private readonly AfmKerningPair[] _pairs;
    private readonly PairIndex _byName;
    private readonly PairIndex _byCode;

    /// <summary>Initializes the table with pairs whose names and codes are complete. The array is kept.</summary>
    public AfmKerningTable(AfmKerningPair[] pairs)
    {
        _pairs = pairs;
        Pairs = Array.AsReadOnly(pairs);

        var nameCount = 0;
        var codeCount = 0;
        foreach (ref readonly var pair in pairs.AsSpan())
        {
            nameCount += HasNames(pair) ? 1 : 0;
            codeCount += HasCodes(pair) ? 1 : 0;
        }

        _byName = new PairIndex(nameCount, pairs.Length);
        _byCode = new PairIndex(codeCount, pairs.Length);
        for (var i = 0; i < pairs.Length; i++)
        {
            // When the file has a pair twice, the first one applies.
            ref readonly var pair = ref pairs[i];
            if (HasNames(pair) && Find(pair.First!, pair.Second!) < 0)
                _byName.Add(HashCode.Combine(pair.First, pair.Second), i);

            if (HasCodes(pair) && Find(pair.FirstCode!.Value, pair.SecondCode!.Value) < 0)
                _byCode.Add(HashCode.Combine(pair.FirstCode.Value, pair.SecondCode.Value), i);
        }
    }

    /// <summary>Gets the pairs, in the order of the file.</summary>
    public ReadOnlyCollection<AfmKerningPair> Pairs { get; }

    /// <summary>Gets the vector of a pair of names, or zero.</summary>
    public AfmVector GetKerning(string first, string second) => GetVector(Find(first, second));

    /// <summary>Gets the vector of a pair of codes, or zero.</summary>
    public AfmVector GetKerning(int firstCode, int secondCode) => GetVector(Find(firstCode, secondCode));

    private static bool HasNames(in AfmKerningPair pair) => pair is { First: not null, Second: not null };

    private static bool HasCodes(in AfmKerningPair pair) => pair is { FirstCode: not null, SecondCode: not null };

    private AfmVector GetVector(int index) => index >= 0 ? new AfmVector(_pairs[index].X, _pairs[index].Y) : default;

    private int Find(string first, string second)
    {
        for (var i = _byName.GetFirst(HashCode.Combine(first, second)); i >= 0; i = _byName.GetNext(i))
        {
            ref readonly var pair = ref _pairs[i];
            if (string.Equals(pair.First, first, StringComparison.Ordinal) && string.Equals(pair.Second, second, StringComparison.Ordinal))
                return i;
        }

        return -1;
    }

    private int Find(int firstCode, int secondCode)
    {
        for (var i = _byCode.GetFirst(HashCode.Combine(firstCode, secondCode)); i >= 0; i = _byCode.GetNext(i))
        {
            ref readonly var pair = ref _pairs[i];
            if (pair.FirstCode == firstCode && pair.SecondCode == secondCode)
                return i;
        }

        return -1;
    }

    /// <summary>A hash table with chaining: the first pair of each bucket, and the pair after each pair in its bucket (plus one: 0 is none).</summary>
    private readonly struct PairIndex
    {
        private readonly int[] _buckets;
        private readonly int[] _next;

        /// <summary>Initializes an index that can hold a number of the pairs of a table: nothing is allocated when it is zero.</summary>
        public PairIndex(int count, int pairCount)
        {
            _buckets = count == 0 ? [] : new int[count];
            _next = count == 0 ? [] : new int[pairCount];
        }

        public int GetFirst(int hash) => _buckets.Length == 0 ? -1 : _buckets[GetBucket(hash)] - 1;

        public int GetNext(int index) => _next[index] - 1;

        public void Add(int hash, int index)
        {
            ref var bucket = ref _buckets[GetBucket(hash)];
            _next[index] = bucket;
            bucket = index + 1;
        }

        private int GetBucket(int hash) => (int)((uint)hash % (uint)_buckets.Length);
    }
}
