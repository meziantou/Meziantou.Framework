using System.Buffers.Binary;

namespace Meziantou.Framework.Fonts;

/// <summary>
/// Reads the <c>MVAR</c> table: how the metrics of the <c>OS/2</c>, <c>hhea</c>, <c>vhea</c> and <c>post</c> tables vary
/// along the axes of a variable font.
/// </summary>
/// <remarks>
/// OpenType specification, "MVAR - Metrics Variations Table". A record names a metric with a tag ("Value tags"), and
/// gives the item of its deltas in the variation store of the table. The ascender, the descender and the line gap have
/// one tag for the fields of <c>OS/2</c> and of <c>hhea</c>, as the reference shaper reads them.
/// </remarks>
internal static class MvarTable
{
    /// <summary>The fields each metric is in, for the tables of a static font: 16-bit numbers, signed except the Windows metrics.</summary>
    private static readonly (uint Tag, uint Table, int Offset, bool IsUnsigned)[] Fields =
    [
        (FontTags.MetricAscender, FontTags.Os2, 68, false),
        (FontTags.MetricAscender, FontTags.Hhea, 4, false),
        (FontTags.MetricDescender, FontTags.Os2, 70, false),
        (FontTags.MetricDescender, FontTags.Hhea, 6, false),
        (FontTags.MetricLineGap, FontTags.Os2, 72, false),
        (FontTags.MetricLineGap, FontTags.Hhea, 8, false),
        (FontTags.MetricWinAscent, FontTags.Os2, 74, true),
        (FontTags.MetricWinDescent, FontTags.Os2, 76, true),
        (ShapingFeature.ToTag("hcrs"), FontTags.Hhea, 18, false),
        (ShapingFeature.ToTag("hcrn"), FontTags.Hhea, 20, false),
        (ShapingFeature.ToTag("hcof"), FontTags.Hhea, 22, false),
        (ShapingFeature.ToTag("sbxs"), FontTags.Os2, 10, false),
        (ShapingFeature.ToTag("sbys"), FontTags.Os2, 12, false),
        (ShapingFeature.ToTag("sbxo"), FontTags.Os2, 14, false),
        (FontTags.MetricSubscriptYOffset, FontTags.Os2, 16, false),
        (ShapingFeature.ToTag("spxs"), FontTags.Os2, 18, false),
        (ShapingFeature.ToTag("spys"), FontTags.Os2, 20, false),
        (ShapingFeature.ToTag("spxo"), FontTags.Os2, 22, false),
        (FontTags.MetricSuperscriptYOffset, FontTags.Os2, 24, false),
        (FontTags.MetricStrikeoutSize, FontTags.Os2, 26, false),
        (FontTags.MetricStrikeoutOffset, FontTags.Os2, 28, false),
        (FontTags.MetricXHeight, FontTags.Os2, 86, false),
        (FontTags.MetricCapHeight, FontTags.Os2, 88, false),
        (FontTags.MetricUnderlineOffset, FontTags.Post, 8, false),
        (FontTags.MetricUnderlineSize, FontTags.Post, 10, false),
    ];

    private static readonly HashSet<uint> KnownTags = new([.. Fields.Select(field => field.Tag), FontTags.MetricVerticalAscender, FontTags.MetricVerticalDescender, FontTags.MetricVerticalLineGap], RandomizedEqualityComparer<uint>.Instance);

    /// <summary>
    /// Reads the deltas of the metrics for an instance, rounded to font units, without the ones that are 0. The records are
    /// sorted by tag and a metric has one: the first one counts when a malformed table has several.
    /// </summary>
    /// <exception cref="InvalidFontException">The table is malformed.</exception>
    public static List<(uint Tag, int Delta)> ReadDeltas(ReadOnlySpan<byte> table, ReadOnlySpan<int> coordinates)
    {
        var deltas = new List<(uint Tag, int Delta)>();
        if (table.Length < 12 || FontBinary.UInt16(table, 0) != 1)
            return deltas;

        var recordSize = FontBinary.UInt16(table, 6);
        var recordCount = FontBinary.UInt16(table, 8);
        var store = FontBinary.UInt16(table, 10);
        if (store == 0 || recordSize < 8)
            return deltas;

        var records = FontBinary.Slice(table, 12, (long)recordCount * recordSize);
        var items = ItemVariationDeltas.Create(table, store, coordinates);
        var read = new HashSet<uint>(RandomizedEqualityComparer<uint>.Instance);
        for (var i = 0; i < recordCount; i++)
        {
            var record = records.Slice(i * recordSize, 8);
            var tag = FontBinary.UInt32(record, 0);
            if (!KnownTags.Contains(tag) || !read.Add(tag))
                continue;

            var delta = ItemVariationStore.Round(items.GetDelta(table, FontBinary.UInt16(record, 4), FontBinary.UInt16(record, 6)));
            if (delta != 0)
            {
                deltas.Add((tag, delta));
            }
        }

        return deltas;
    }

    /// <summary>Adds the deltas of the metrics to the fields of the tables of a static font. A field that a table does not have is passed over.</summary>
    public static void ApplyDeltas(IReadOnlyList<(uint Tag, int Delta)> deltas, SortedDictionary<uint, byte[]> tables)
    {
        foreach (var (tag, delta) in deltas)
        {
            foreach (var field in Fields)
            {
                if (field.Tag != tag || !tables.TryGetValue(field.Table, out var table) || table.Length < field.Offset + 2)
                    continue;

                var value = table.AsSpan(field.Offset, 2);
                if (field.IsUnsigned)
                {
                    BinaryPrimitives.WriteUInt16BigEndian(value, (ushort)Math.Clamp(BinaryPrimitives.ReadUInt16BigEndian(value) + delta, 0, ushort.MaxValue));
                }
                else
                {
                    BinaryPrimitives.WriteInt16BigEndian(value, (short)Math.Clamp(BinaryPrimitives.ReadInt16BigEndian(value) + delta, short.MinValue, short.MaxValue));
                }
            }
        }
    }
}
