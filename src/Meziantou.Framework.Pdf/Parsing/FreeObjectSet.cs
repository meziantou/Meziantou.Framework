using System.Runtime.InteropServices;

namespace Meziantou.Framework.Pdf.Parsing;

/// <summary>
/// The numbers of the free objects of cross-reference sections. A file whose objects are few and numbered sparsely has
/// many free entries, which compress well: a run of 64 numbers takes one entry of a dictionary.
/// </summary>
internal sealed class FreeObjectSet
{
    private readonly Dictionary<int, ulong> _words = [];

    public bool Contains(int number) => _words.TryGetValue(number >> 6, out var word) && (word & (1UL << (number & 63))) != 0;

    public void Add(int number)
    {
        ref var word = ref CollectionsMarshal.GetValueRefOrAddDefault(_words, number >> 6, out _);
        word |= 1UL << (number & 63);
    }

    public void UnionWith(FreeObjectSet other)
    {
        foreach (var (key, value) in other._words)
        {
            ref var word = ref CollectionsMarshal.GetValueRefOrAddDefault(_words, key, out _);
            word |= value;
        }
    }
}
