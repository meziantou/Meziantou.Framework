using System.IO.Compression;
using System.Text;
using Meziantou.Framework.Pdf.Objects;

namespace Meziantou.Framework.Pdf.Text;

/// <summary>
/// The characters of the CIDs of the character collections of Adobe for Chinese, Japanese and Korean (ISO 32000-2, 9.7.3):
/// the text of a composite font that has no ToUnicode CMap and whose codes are CIDs (9.10.2).
/// </summary>
/// <remarks>
/// The characters are those of the Unicode CMaps of Adobe (<c>CharacterCollections/*.bin</c>, written by
/// <c>eng/pdf/update-character-collections.cs</c>, which describes the format). The variants of a glyph that no Unicode
/// value selects have no character.
/// </remarks>
internal sealed class CidCollection
{
    private static readonly Lazy<CidCollection> Japan1 = new(() => new(CidCollectionData.Japan1Bytes, halfWidthSpace: 231));
    private static readonly Lazy<CidCollection> GB1 = new(() => new(CidCollectionData.GB1Bytes, halfWidthSpace: 7716, halfWidthLetters: 814));
    private static readonly Lazy<CidCollection> Cns1 = new(() => new(CidCollectionData.CNS1Bytes, halfWidthSpace: 13648));
    private static readonly Lazy<CidCollection> Korea1 = new(() => new(CidCollectionData.Korea1Bytes, halfWidthSpace: 8094));
    private static readonly Lazy<CidCollection> KR = new(() => new(CidCollectionData.KRBytes, halfWidthSpace: null));

    // The code point of each CID, or 0
    private readonly int[] _characters;
    private readonly string?[] _texts;

    // The CIDs of the half-width ASCII characters: the space, and the first one of the others, which are in order
    private readonly int? _halfWidthSpace;
    private readonly int? _halfWidthLetters;

    // The first CID of each character: the variants of a glyph come after it
    private readonly Lazy<Dictionary<int, int>> _cids;

    private CidCollection(ReadOnlySpan<byte> data, int? halfWidthSpace, int? halfWidthLetters = null)
    {
        _halfWidthSpace = halfWidthSpace;
        _halfWidthLetters = halfWidthLetters ?? halfWidthSpace + 1;
        _cids = new(CreateCids);
        using var stream = new MemoryStream();
        using (var brotli = new BrotliStream(new MemoryStream(data.ToArray()), CompressionMode.Decompress))
        {
            brotli.CopyTo(stream);
        }

        var characters = new List<int>(capacity: 32768);
        var previous = 0;
        var value = 0u;
        var shift = 0;
        foreach (var b in stream.GetBuffer().AsSpan(0, (int)stream.Length))
        {
            value |= (uint)(b & 0x7F) << shift;
            shift += 7;
            if (b < 0x80)
            {
                previous += (int)(value >> 1) ^ -(int)(value & 1);
                characters.Add(previous);
                value = 0;
                shift = 0;
            }
        }

        _characters = [.. characters];
        _texts = new string?[_characters.Length];
    }

    /// <summary>Gets the collection of a CIDFont, or <see langword="null"/> when its characters are not known, such as the collection <c>Identity</c>.</summary>
    public static CidCollection? TryGet(PdfDictionary cidFont)
    {
        return TryGetOrdering(cidFont) switch
        {
            "Japan1" => Japan1.Value,
            "GB1" => GB1.Value,
            "CNS1" => Cns1.Value,
            "Korea1" => Korea1.Value,
            "KR" => KR.Value,
            _ => null,
        };
    }

    /// <summary>Gets the name of the collection of Adobe of a CIDFont (<c>Japan1</c>), or <see langword="null"/> when it has another registry.</summary>
    public static string? TryGetOrdering(PdfDictionary cidFont)
    {
        return cidFont.Get<PdfDictionary>(PdfNames.CIDSystemInfo) is { } info && GetText(info, PdfNames.Registry) is "Adobe" ? GetText(info, PdfNames.Ordering) : null;

        static string? GetText(PdfDictionary info, PdfName key) => info.Get<PdfString>(key) is { } value ? Encoding.Latin1.GetString(value.Bytes.Span) : null;
    }

    /// <summary>Gets the text of a CID, or <see langword="null"/> when its character is not known.</summary>
    public string? GetText(int cid)
    {
        if ((uint)cid >= (uint)_characters.Length || _characters[cid] is 0)
            return null;

        return _texts[cid] ??= char.ConvertFromUtf32(_characters[cid]);
    }

    /// <summary>Gets the CID of a character, or <see langword="null"/> when the collection does not have it.</summary>
    /// <param name="character">The code point.</param>
    /// <param name="isHalfWidth">Whether the ASCII characters are the half-width ones, not the proportional ones.</param>
    public int? GetCid(int character, bool isHalfWidth)
    {
        if (isHalfWidth && _halfWidthSpace is not null && character is >= ' ' and <= '~')
            return character == ' ' ? _halfWidthSpace : _halfWidthLetters + character - '!';

        return _cids.Value.TryGetValue(character, out var cid) ? cid : null;
    }

    private Dictionary<int, int> CreateCids()
    {
        var result = new Dictionary<int, int>(_characters.Length);
        for (var cid = 0; cid < _characters.Length; cid++)
        {
            if (_characters[cid] != 0)
            {
                result.TryAdd(_characters[cid], cid);
            }
        }

        return result;
    }
}
