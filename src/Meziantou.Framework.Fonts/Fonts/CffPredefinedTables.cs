namespace Meziantou.Framework.Fonts;

/// <summary>
/// The predefined encodings and charsets of the Compact Font Format (Adobe Technical Note #5176, Appendices B and C). They
/// are kept as ranges of consecutive string identifiers (<see cref="CffStandardStrings"/>).
/// </summary>
internal static class CffPredefinedTables
{
    /// <summary>The names of the codes of the standard encoding; <see langword="null"/> for a code without glyph.</summary>
    public static readonly Lazy<string?[]> StandardEncoding = new(() => CreateEncoding(
    [
        (32, 1, 95), (161, 96, 15), (177, 111, 4), (182, 115, 8), (191, 123, 1), (193, 124, 8), (202, 132, 2), (205, 134, 4),
        (225, 138, 1), (227, 139, 1), (232, 140, 4), (241, 144, 1), (245, 145, 1), (248, 146, 4),
    ]));

    /// <summary>The names of the codes of the expert encoding; <see langword="null"/> for a code without glyph.</summary>
    public static readonly Lazy<string?[]> ExpertEncoding = new(() => CreateEncoding(
    [
        (32, 1, 1), (33, 229, 2), (36, 231, 8), (44, 13, 3), (47, 99, 1), (48, 239, 10), (58, 27, 2), (60, 249, 4),
        (65, 253, 5), (73, 258, 1), (76, 259, 4), (82, 263, 3), (86, 266, 1), (87, 109, 2), (89, 267, 3), (93, 270, 34),
        (161, 304, 3), (166, 307, 5), (172, 312, 1), (175, 313, 1), (178, 314, 2), (182, 316, 3), (188, 158, 1), (189, 155, 1),
        (190, 163, 1), (191, 319, 7), (200, 326, 1), (201, 150, 1), (202, 164, 1), (203, 169, 1), (204, 327, 52),
    ]));

    /// <summary>The string identifiers of the 166 glyphs of the expert charset.</summary>
    public static readonly Lazy<int[]> ExpertCharset = new(() => CreateCharset(
    [
        (0, 2), (229, 10), (13, 3), (99, 1), (239, 10), (27, 2), (249, 18), (109, 2), (267, 52), (158, 1), (155, 1), (163, 1),
        (319, 8), (150, 1), (164, 1), (169, 1), (327, 52),
    ]));

    /// <summary>The string identifiers of the 87 glyphs of the expert subset charset.</summary>
    public static readonly Lazy<int[]> ExpertSubsetCharset = new(() => CreateCharset(
    [
        (0, 2), (231, 2), (235, 4), (13, 3), (99, 1), (239, 10), (27, 2), (249, 3), (253, 14), (109, 2), (267, 4), (272, 1),
        (300, 3), (305, 1), (314, 2), (158, 1), (155, 1), (163, 1), (320, 7), (150, 1), (164, 1), (169, 1), (327, 20),
    ]));

    private static string?[] CreateEncoding(ReadOnlySpan<(int Code, int StringId, int Count)> ranges)
    {
        var result = new string?[256];
        foreach (var (code, stringId, count) in ranges)
        {
            for (var i = 0; i < count; i++)
            {
                result[code + i] = CffStandardStrings.Names[stringId + i];
            }
        }

        return result;
    }

    private static int[] CreateCharset(ReadOnlySpan<(int StringId, int Count)> ranges)
    {
        var result = new List<int>();
        foreach (var (stringId, count) in ranges)
        {
            result.AddRange(Enumerable.Range(stringId, count));
        }

        return [.. result];
    }
}
