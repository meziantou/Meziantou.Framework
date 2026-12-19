using System.Globalization;
using System.Text;
using Meziantou.Framework.Pdf.Objects;

namespace Meziantou.Framework.Pdf.Fonts;

/// <summary>
/// The glyphs a document shows with an embedded font as Type 3 glyphs (ISO 32000-2, 9.6.4): the glyphs the font draws
/// with its own colors, and every glyph of a font without outlines. A Type 3 font has codes of one byte: the glyphs are
/// spread over fonts of 256 glyphs, in the order the document shows them.
/// </summary>
internal sealed class ColorFontUsage
{
    private const int CodesPerFont = 256;
    private const int SpaceCode = 32;

    private readonly EmbeddedPdfFont _font;
    private readonly List<Part> _parts = [];
    private readonly Dictionary<int, (Part Part, int Code)> _codes = [];
    private ColorGlyphWriter? _writer;

    public ColorFontUsage(EmbeddedPdfFont font)
    {
        _font = font;
    }

    /// <summary>Gets the reference to the first Type 3 font, creating it on first use.</summary>
    public PdfReference GetFirstReference(PdfDocument document) => (_parts.Count == 0 ? AddPart(document) : _parts[0]).Reference;

    /// <summary>Gets the Type 3 font and the code of a glyph, adding it to the fonts on first use.</summary>
    public (PdfReference Font, int Code) GetCode(PdfDocument document, int glyph)
    {
        if (!_codes.TryGetValue(glyph, out var value))
        {
            var part = _parts.Count == 0 || _parts[^1].Glyphs.Count == CodesPerFont ? AddPart(document) : _parts[^1];
            if (part.Glyphs.Count == SpaceCode)
            {
                // The word spacing moves the glyphs of the code 32 of the fonts of one byte (9.3.3): the code is left empty
                part.Glyphs.Add(-1);
            }

            part.Glyphs.Add(glyph);
            value = (part, part.Glyphs.Count - 1);
            _codes.Add(glyph, value);
        }

        return (value.Part.Reference, value.Code);
    }

    /// <summary>Records the text of a glyph, for the <c>ToUnicode</c> CMap.</summary>
    /// <returns><see langword="false"/> when the glyph already shows another text in the document.</returns>
    public bool Record(PdfDocument document, int glyph, string text)
    {
        GetCode(document, glyph);
        var (part, code) = _codes[glyph];
        if (part.Texts.TryGetValue(code, out var existing))
            return string.Equals(existing, text, StringComparison.Ordinal);

        part.Texts.Add(code, text);
        part.Version++;
        return true;
    }

    private Part AddPart(PdfDocument document)
    {
        var part = new Part(document.Objects.Add(new PdfDictionary()), new PdfDictionary());
        _parts.Add(part);
        return part;
    }

    /// <summary>Writes the Type 3 fonts, when glyphs were added since they were written.</summary>
    public void Write(PdfDocument document)
    {
        foreach (var part in _parts)
        {
            if (part.WrittenGlyphs == part.Glyphs.Count && part.WrittenVersion == part.Version)
                continue;

            // The description of a glyph does not change: only the new glyphs are written
            for (var code = part.WrittenGlyphs; code < part.Glyphs.Count; code++)
            {
                var stream = new PdfStream();
                var builder = new PdfContentBuilder(document, part.Resources, stream);
                if (part.Glyphs[code] < 0)
                {
                    builder.AppendRawContent("0 0 d0"u8);
                }
                else
                {
                    (_writer ??= new ColorGlyphWriter(document, _font)).Write(builder, part.Glyphs[code]);
                }

                builder.Complete();
                part.CharProcs[PdfName.Create(GetGlyphName(code))] = document.Objects.Add(stream);
            }

            part.WrittenGlyphs = part.Glyphs.Count;
            part.WrittenVersion = part.Version;

            var widths = new PdfArray();
            var differences = new PdfArray(PdfInteger.Get(0));
            for (var code = 0; code < part.Glyphs.Count; code++)
            {
                widths.Add(part.Glyphs[code] < 0 ? PdfInteger.Get(0) : PdfObjectFactory.Number(_font.GetWidth(part.Glyphs[code])));
                differences.Add(PdfName.Create(GetGlyphName(code)));
            }

            if (part.Glyphs.Count == 0)
            {
                // A font no glyph was shown with yet: one empty glyph
                widths.Add(PdfInteger.Get(0));
            }

            var toUnicode = new PdfStream();
            toUnicode.SetData(CreateToUnicode(part.Texts));
            part.ToUnicode = EmbeddedFontUsage.Set(document, part.ToUnicode, toUnicode);
            document.Objects.Set(part.Reference, new PdfDictionary
            {
                [PdfNames.Type] = PdfNames.Font,
                [PdfNames.Subtype] = PdfNames.Type3,
                [PdfNames.Name] = PdfName.Create(_font.PostScriptName),

                // Nothing is assumed of the box of the glyphs (9.6.4, Table 110)
                [PdfNames.FontBBox] = PdfArray.FromNumbers(0, 0, 0, 0),
                [PdfNames.FontMatrix] = PdfArray.FromNumbers(0.001, 0, 0, 0.001, 0, 0),
                [PdfNames.CharProcs] = part.CharProcs,
                [PdfNames.Encoding] = new PdfDictionary
                {
                    [PdfNames.Type] = PdfNames.Encoding,
                    [PdfNames.Differences] = differences,
                },
                [PdfNames.FirstChar] = PdfInteger.Get(0),
                [PdfNames.LastChar] = PdfInteger.Get(Math.Max(0, part.Glyphs.Count - 1)),
                [PdfNames.Widths] = widths,
                [PdfNames.Resources] = part.Resources,
                [PdfNames.ToUnicode] = part.ToUnicode,
            });
        }
    }

    private static string GetGlyphName(int code) => "g" + code.ToString(CultureInfo.InvariantCulture);

    /// <summary>Creates a <c>ToUnicode</c> CMap (9.10.3) of codes on one byte.</summary>
    private static byte[] CreateToUnicode(Dictionary<int, string> texts)
    {
        var builder = new StringBuilder();
        builder.Append("/CIDInit /ProcSet findresource begin\n12 dict begin\nbegincmap\n");
        builder.Append("/CIDSystemInfo << /Registry (Adobe) /Ordering (UCS) /Supplement 0 >> def\n");
        builder.Append("/CMapName /Adobe-Identity-UCS def\n/CMapType 2 def\n");
        builder.Append("1 begincodespacerange\n<00> <FF>\nendcodespacerange\n");
        var entries = texts.Keys.Order().ToArray();
        for (var start = 0; start < entries.Length; start += 100)
        {
            var count = Math.Min(100, entries.Length - start);
            builder.Append(count.ToString(CultureInfo.InvariantCulture)).Append(" beginbfchar\n");
            for (var i = start; i < start + count; i++)
            {
                builder.Append('<').Append(entries[i].ToString("X2", CultureInfo.InvariantCulture)).Append("> <");
                foreach (var c in texts[entries[i]])
                {
                    builder.Append(((int)c).ToString("X4", CultureInfo.InvariantCulture));
                }

                builder.Append(">\n");
            }

            builder.Append("endbfchar\n");
        }

        builder.Append("endcmap\nCMapName currentdict /CMap defineresource pop\nend\nend\n");
        return Encoding.ASCII.GetBytes(builder.ToString());
    }

    /// <summary>A Type 3 font: its glyphs by code, their texts and the objects already written.</summary>
    private sealed class Part(PdfReference reference, PdfDictionary resources)
    {
        public PdfReference Reference { get; } = reference;

        public PdfDictionary Resources { get; } = resources;

        public PdfDictionary CharProcs { get; } = new();

        public List<int> Glyphs { get; } = [];

        public Dictionary<int, string> Texts { get; } = [];

        public PdfReference? ToUnicode { get; set; }

        public int WrittenGlyphs { get; set; }

        public int WrittenVersion { get; set; } = -1;

        public int Version { get; set; }
    }
}
