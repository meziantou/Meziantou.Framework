using System.Collections.Concurrent;

namespace Meziantou.Framework.Fonts;

/// <summary>The deltas of an item variation store for an instance of a variable font (<see cref="ItemVariationStore"/>).</summary>
/// <remarks>
/// <para>
/// Reading a delta is a sum over the regions of its item: a few of them in a font (32 in the largest fonts of macOS), but
/// up to 65,535 in a hostile one, where every glyph, every value of a positioning lookup and every record of a table
/// can refer to the same item. The deltas of the items of more than <see cref="MaxDirectRegions"/> regions are kept: each
/// one is added up once for the instance, so that a delta costs at most <see cref="MaxDirectRegions"/> regions once
/// every item was read, and all of them together cost, and keep, no more than a small multiple of the table.
/// </para>
/// <para>
/// This bound needs items that are not the same bytes: the subtables of a store do not overlap (several offsets can give
/// the same subtable, whose items are then the same). A store whose large subtables overlap is malformed.
/// </para>
/// <para>The instance is shared by threads: two threads that read an item at the same time can both add it up.</para>
/// </remarks>
internal sealed class ItemVariationDeltas
{
    /// <summary>The number of regions up to which the delta of an item is added up each time it is read.</summary>
    internal const int MaxDirectRegions = 64;

    /// <summary>The bytes of the items that are kept, all together, relative to the table: a valid store has at most its own length.</summary>
    private const int MaxKeptItemFactor = 2;

    private readonly int _store;
    private readonly double[] _scalars;
    private readonly ConcurrentDictionary<(int Subtable, int Item), double>? _kept;
    private long _regionsRead;

    private ItemVariationDeltas(int store, double[] scalars, ConcurrentDictionary<(int Subtable, int Item), double>? kept)
    {
        _store = store;
        _scalars = scalars;
        _kept = kept;
    }

    /// <summary>Gets the number of regions that were read for the deltas that are kept. The tests check that it is bounded by the size of the table.</summary>
    internal long KeptRegionsRead => Interlocked.Read(ref _regionsRead);

    /// <summary>Gets the number of deltas that are kept.</summary>
    internal int KeptCount => _kept?.Count ?? 0;

    /// <summary>Computes the scalars of the regions of a store for an instance.</summary>
    /// <param name="table">The table that contains the store.</param>
    /// <param name="store">The position of the store in the table.</param>
    /// <param name="coordinates">The normalized coordinates of the instance, as 2.14 fixed-point numbers.</param>
    /// <exception cref="InvalidFontException">The regions are not inside the table, or the subtables overlap.</exception>
    public static ItemVariationDeltas Create(ReadOnlySpan<byte> table, int store, ReadOnlySpan<int> coordinates)
    {
        var scalars = ItemVariationStore.ComputeScalars(table, store, coordinates);
        if (scalars.Length == 0 || !HasLargeItems(table, store, out var isOverlapping))
            return new ItemVariationDeltas(store, scalars, kept: null);

        if (isOverlapping)
            throw FontErrors.Invalid("a variation store has subtables that overlap.");

        return new ItemVariationDeltas(store, scalars, new ConcurrentDictionary<(int Subtable, int Item), double>());
    }

    /// <summary>Gets the delta of an item, which is not rounded; 0 for an item the store does not have.</summary>
    /// <param name="table">The table that contains the store.</param>
    /// <param name="outer">The index of the subtable of the item.</param>
    /// <param name="inner">The index of the item in its subtable.</param>
    /// <exception cref="InvalidFontException">The deltas of the item are not inside the table.</exception>
    public double GetDelta(ReadOnlySpan<byte> table, int outer, int inner)
    {
        if (_scalars.Length == 0)
            return 0;

        var subtable = ItemVariationStore.GetSubtable(table, _store, outer);
        if (subtable == 0)
            return 0;

        if (_kept is null)
            return ItemVariationStore.GetItemDelta(table, subtable, inner, _scalars);

        var regionCount = FontBinary.UInt16(table, subtable + 4);
        if (regionCount <= MaxDirectRegions || inner >= FontBinary.UInt16(table, subtable))
            return ItemVariationStore.GetItemDelta(table, subtable, inner, _scalars);

        if (!_kept.TryGetValue((subtable, inner), out var delta))
        {
            delta = ItemVariationStore.GetItemDelta(table, subtable, inner, _scalars);
            Interlocked.Add(ref _regionsRead, regionCount);
            _kept.TryAdd((subtable, inner), delta);
        }

        return delta;
    }

    /// <summary>
    /// Tells whether a store has items of more than <see cref="MaxDirectRegions"/> regions, and whether its subtables that
    /// have such items overlap: their items are then longer, together, than the table allows.
    /// </summary>
    /// <remarks>A subtable that is not inside the table has no item here: reading one of its items is an error.</remarks>
    internal static bool HasLargeItems(ReadOnlySpan<byte> table, int store, out bool isOverlapping)
    {
        isOverlapping = false;
        HashSet<uint>? subtables = null;
        long length = 0;
        var subtableCount = FontBinary.UInt16(table, store + 6);
        for (var i = 0; i < subtableCount; i++)
        {
            var offset = FontBinary.UInt32(table, store + 8 + (i * 4));
            var subtable = store + (long)offset;
            if (offset == 0 || subtable > table.Length - 6)
                continue;

            var regionCount = FontBinary.UInt16(table, (int)subtable + 4);
            if (regionCount <= MaxDirectRegions)
                continue;

            subtables ??= new HashSet<uint>(RandomizedEqualityComparer<uint>.Instance);
            if (!subtables.Add(offset))
                continue;

            var available = table.Length - (subtable + 6 + (regionCount * 2L));
            var items = (long)FontBinary.UInt16(table, (int)subtable) * ItemVariationStore.GetRowLength(FontBinary.UInt16(table, (int)subtable + 2), regionCount);
            length += Math.Clamp(items, 0, Math.Max(available, 0));
        }

        isOverlapping = length > (long)table.Length * MaxKeptItemFactor;
        return subtables is not null;
    }
}
