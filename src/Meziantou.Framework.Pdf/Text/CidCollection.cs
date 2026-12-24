using System.Text;
using Meziantou.Framework.Pdf.Objects;

namespace Meziantou.Framework.Pdf.Text;

/// <summary>
/// The characters of the CIDs of the character collections of Adobe for Chinese, Japanese and Korean (ISO 32000-2, 9.7.3):
/// the text of a composite font that has no ToUnicode CMap and whose codes are CIDs (9.10.2).
/// </summary>
/// <remarks>
/// The CIDs of a collection follow the order of the character sets it is made of: a range of CIDs is a range of the codes
/// of a code page, which the base class library has. The tables below give these ranges, and the characters outside them.
/// The characters of the national standards are known (JIS X 0208 with the extensions of code page 932, GB 2312, Big Five
/// and KS X 1001 with the syllables of code page 949); those of the later supplements and the variants of a glyph are not.
/// </remarks>
internal sealed class CidCollection
{
    private const char NoCharacter = '\0';

    private static readonly Lazy<CidCollection> Japan1 = new(() => new(
        codePage: 932,
        length: 9539,
        [
            (1, 0x20, 0x7E), (231, 0x20, 0x7E), (327, 0xA1, 0xDF), (633, 0x8140, 0x8491), (1125, 0x889F, 0x9FFC), (5500, 0xE040, 0xEAA2), (7555, 0x8740, 0x8775), (7608, 0x8780, 0x878F),
            (8092, 0xEEEF, 0xEEF8), (8359, 0xED40, 0xEDB3), (8474, 0xEDB5, 0xEEEC), (8720, 0x20, 0x7E), (8950, 0x20, 0x7E), (9444, 0x20, 0x7E),
        ],
        [
            (61, "¥"), (93, "¦}\u203E"),
            (96, "’\\‘|~¡¢£⁄ƒ§¤“«‹›ﬁﬂ\u2012†‡·¶•‚„”»…‰¿"),
            (139, "ÆªŁØŒºæıłøœß-©¬®°±²³µ¹¼½¾ÀÁÂÃÄÅÇÈÉÊËÌÍÎÏÐÑÒÓÔÕÖ×ÙÚÛÜÝÞàáâãäåçèéêëìíîïðñòóôõö÷ùúûüýþÿŠŸ\0\0š™ž"),
            (291, "¥"), (325, "\u203E"),
            (7479, "─━│┃┄┅┆┇┈┉┊┋┌┍┎┏┐┑┒┓└┕┖┗┘┙┚┛├┝┞┟┠┡┢┣┤┥┦┧┨┩┪┫┬┭┮┯┰┱┲┳┴┵┶┷┸┹┺┻┼┽┾┿╀╁╂╃╄╅╆╇╈╉╊"),
            (7624, "∮∑√⊥∠∟⊿∩∪"),
            (7887, "、。\u203E＿ー\u2015\u2010〜‖｜…‥（）〔〕﹇﹈｛｝〈〉《》「」『』【】＝ぁぃぅぇぉっゃゅょゎァィゥェォッャュョヮヵヶ"),
            (7956, "〝〞ゔゕゖ"), (8718, "¬\\"), (8780, "¥"), (8812, "¦}\u203E"), (9010, "¥"), (9044, "\u203E"), (9504, "¥"), (9536, "¦}\u203E"),
        ]));

    private static readonly Lazy<CidCollection> GB1 = new(() => new(
        codePage: 936,
        length: 10059,
        [
            (1, 0x20, 0x7E), (96, 0xA1A1, 0xA1FE), (190, 0xA2B1, 0xA6D8), (602, 0xA7A1, 0xA8BA), (699, 0xA8C0, 0xA8E9), (738, 0xA9A4, 0xA9EF), (814, 0x21, 0x7E), (908, 0xA8A1, 0xA8BA),
            (939, 0xA8C0, 0xA8C0), (940, 0xB0A1, 0xF7FE), (9897, 0xA2A1, 0xA2AA), (9907, 0xA840, 0xA988),
        ],
        [
            (573, "，。、：；！？︵︶︹︺︿﹀︽︾﹁﹂﹃﹄〖〗︻︼︷︸︱…︳︴"), (694, "ɑḿńňǹ"), (934, "ɑḿńňǹ"), (7703, "〇～‖〓．＝［］￣ü©™…"),
        ]));

    // The code page has a few characters out of the order of their strokes, which is the order of the CIDs
    private static readonly Lazy<CidCollection> Cns1 = new(() => new(
        codePage: 950,
        length: 17601,
        [
            (1, 0x20, 0x7E), (99, 0xA140, 0xA158), (128, 0xA15D, 0xA1F5), (247, 0xA1F7, 0xA1F7), (248, 0xA1F6, 0xA1F6), (249, 0xA1F8, 0xA3BB),
            (595, 0xA440, 0xACFD), (2007, 0xAD40, 0xAFCF), (2431, 0xACFE, 0xACFE), (2432, 0xAFD0, 0xBBC7), (4308, 0xBE52, 0xBE52), (4309, 0xBBC8, 0xBE51), (4696, 0xBE53, 0xC1AA), (5221, 0xC2CB, 0xC2CB),
            (5222, 0xC1AB, 0xC2CA), (5411, 0xC2CC, 0xC360), (5495, 0xC456, 0xC456), (5496, 0xC361, 0xC3B8), (5550, 0xC3BA, 0xC3BA), (5551, 0xC3B9, 0xC3B9), (5552, 0xC3BB, 0xC455), (5642, 0xC457, 0xC67E),
            (5996, 0xC940, 0xC949), (6006, 0xC94B, 0xC96B), (6039, 0xC9BE, 0xC9BE), (6040, 0xC96C, 0xC9BD), (6088, 0xC9BF, 0xC9EC), (6134, 0xCAF7, 0xCAF7), (6135, 0xC9ED, 0xCAF6), (6302, 0xCAF8, 0xD6CB),
            (8142, 0xDADF, 0xDADF), (8143, 0xD6CD, 0xD779), (8251, 0xD77B, 0xDADE), (8788, 0xD6CC, 0xD6CC), (8789, 0xDAE0, 0xDBA6), (8889, 0xD77A, 0xD77A), (8890, 0xDBA7, 0xDDFB), (9289, 0xDDFD, 0xE8A2),
            (10926, 0xEBF1, 0xEBF1), (10927, 0xE8A3, 0xE975), (11073, 0xECDE, 0xECDE), (11074, 0xE976, 0xEB5A), (11361, 0xF0CB, 0xF0CB), (11362, 0xEB5B, 0xEBF0), (11478, 0xEBF2, 0xECDD), (11615, 0xECDF, 0xEDA9),
            (11719, 0xF056, 0xF056), (11720, 0xEDAA, 0xEEEA), (11942, 0xEEEC, 0xF055), (12140, 0xF057, 0xF0CA), (12222, 0xF0CC, 0xF162), (12308, 0xEEEB, 0xEEEB), (12309, 0xF163, 0xF16A), (12317, 0xF16C, 0xF267),
            (12470, 0xF269, 0xF2C2), (12526, 0xF4B5, 0xF4B5), (12527, 0xF2C3, 0xF374), (12640, 0xF16B, 0xF16B), (12641, 0xF375, 0xF465), (12783, 0xF268, 0xF268), (12784, 0xF466, 0xF4B4), (12829, 0xF4B6, 0xF4FC),
            (12900, 0xF663, 0xF663), (12901, 0xF4FD, 0xF662), (13095, 0xF664, 0xF976), (13585, 0xF9C4, 0xF9C4), (13586, 0xF977, 0xF9C3), (13629, 0xF9C5, 0xF9C5), (13630, 0xF9C7, 0xF9D1), (13641, 0xF9C6, 0xF9C6),
            (13642, 0xF9D2, 0xF9D5), (13648, 0x20, 0x7E), (14056, 0xF9D6, 0xF9E8), (14078, 0xF9EC, 0xF9F8), (17408, 0x20, 0x7E), (17506, 0x20, 0x7E),
        ],
        [
            (96, "©™…"), (503, "ˊˇˋ①②③④⑤⑥⑦⑧⑨⑩⑴⑵⑶⑷⑸⑹⑺⑻⑼⑽ⅰⅱⅲⅳⅴⅵⅶⅷⅸⅹ丨丶丿亅亠冂冖冫勹匸卩厶夂宀巛幺广廴彐彡攴无疒癶辵隶"),
        ]));

    private static readonly Lazy<CidCollection> Korea1 = new(() => new(
        codePage: 949,
        length: 18350,
        [
            (1, 0x20, 0x7E), (101, 0xA1A1, 0xA2E5), (264, 0xA3A1, 0xA4D3), (409, 0xA4D5, 0xC8FE), (3436, 0xCAA1, 0xFDFE), (8094, 0x20, 0x7E), (9333, 0x8141, 0xC652), (18155, 0x20, 0x7E), (18255, 0x20, 0x7E),
        ],
        [
            (96, "₩\u2010©™⋯"), (8056, "、。‥\u00AD\u2015∥～〔〕〈〉《》「」『』【】〓！（），．：；＜＝＞？［］＿｛｜｝～"), (8188, "\u203E~\\"), (18349, "\u203E"),
        ]));

    private readonly char[] _characters;
    private readonly string?[] _texts;

    private CidCollection(int codePage, int length, ReadOnlySpan<(ushort Cid, ushort First, ushort Last)> ranges, ReadOnlySpan<(ushort Cid, string Characters)> others)
    {
        _characters = new char[length];
        _texts = new string?[length];
        var charset = CMapCharset.CodePage(codePage);
        foreach (var (cid, first, last) in ranges)
        {
            AddRange(charset, codePage, cid, first, last);
        }

        foreach (var (cid, characters) in others)
        {
            characters.CopyTo(_characters.AsSpan(cid));
        }
    }

    /// <summary>Gets the collection of a CIDFont, or <see langword="null"/> when its characters are not known, such as the collection <c>Identity</c>.</summary>
    public static CidCollection? TryGet(PdfDictionary cidFont)
    {
        if (cidFont.Get<PdfDictionary>(PdfNames.CIDSystemInfo) is not { } info || GetText(info, PdfNames.Registry) is not "Adobe")
            return null;

        return GetText(info, PdfNames.Ordering) switch
        {
            "Japan1" => Japan1.Value,
            "GB1" => GB1.Value,
            "CNS1" => Cns1.Value,
            "Korea1" => Korea1.Value,
            _ => null,
        };

        static string? GetText(PdfDictionary info, PdfName key) => info.Get<PdfString>(key) is { } value ? Encoding.Latin1.GetString(value.Bytes.Span) : null;
    }

    /// <summary>Gets the text of a CID, or <see langword="null"/> when its character is not known.</summary>
    public string? GetText(int cid)
    {
        if ((uint)cid >= (uint)_characters.Length || _characters[cid] is NoCharacter)
            return null;

        return _texts[cid] ??= _characters[cid].ToString();
    }

    /// <summary>Gives the characters of the codes of a range to consecutive CIDs.</summary>
    private void AddRange(CMapCharset charset, int codePage, int cid, int first, int last)
    {
        for (var code = first; code <= last; code++)
        {
            if (code < 0x100)
            {
                // The printable characters of ASCII, and the half-width katakana
                _characters[cid++] = (char)(code < 0x80 ? code : 0xFF61 + code - 0xA1);
                continue;
            }

            // The codes of the national standard, whose bytes are both from 0xA1, and those its extension adds around them are
            // two character sets: a range has the codes of one of them
            if (codePage is 936 or 949 && IsStandard(code) != IsStandard(first))
                continue;

            if (charset.Decode((uint)code, length: 2) is not [var character])
                continue;

            // The user-defined characters, and the second codes that KS X 1001 gives to a hanja that has several readings: the
            // collections do not have them
            if (character is (>= '\uE000' and < '\uF900') || (codePage == 949 && character is >= '\uF900' and < '\uFB00'))
                continue;

            _characters[cid++] = character;
        }

        static bool IsStandard(int code) => code >= 0xA100 && (code & 0xFF) >= 0xA1;
    }
}
