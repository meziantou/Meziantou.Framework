namespace Meziantou.Framework.Fonts;

/// <summary>
/// The feature name table of Apple Advanced Typography (<c>feat</c>): Apple TrueType Reference Manual, "The 'feat'
/// table". It lists the features of the font and their settings.
/// </summary>
/// <remarks>
/// Only the types of the features are kept: the shaping asks which ones the font has. The features can share one array of
/// settings, so that keeping the settings of each feature could take far more memory than the table.
/// </remarks>
internal sealed class FeatTable
{
    private readonly HashSet<int> _types;

    private FeatTable(HashSet<int> types)
    {
        _types = types;
    }

    /// <exception cref="InvalidFontException">The table is malformed.</exception>
    public static FeatTable Read(ReadOnlySpan<byte> table)
    {
        if (FontBinary.UInt32(table, 0) != 0x00010000)
            throw FontErrors.InvalidTable(FontTags.Feat, "the version is not supported.");

        var count = FontBinary.UInt16(table, 4);
        FontBinary.EnsureRange(table, 12, count * 12L);
        var types = new HashSet<int>(count, RandomizedEqualityComparer<int>.Instance);
        for (var i = 0; i < count; i++)
        {
            var record = 12 + (i * 12);
            FontBinary.EnsureRange(table, FontBinary.Offset32(table, record + 4), FontBinary.UInt16(table, record + 2) * 4L);
            types.Add(FontBinary.UInt16(table, record));
        }

        return new FeatTable(types);
    }

    /// <summary>Determines whether the font has a feature.</summary>
    public bool HasFeature(int type) => _types.Contains(type);
}
