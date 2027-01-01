using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Meziantou.Framework.Fonts;
using Meziantou.Framework.Pdf.Objects;

namespace Meziantou.Framework.Pdf.Fonts;

/// <summary>
/// The glyphs a document shows with an embedded font, and the text of each one. When the document is saved, they
/// become the font objects: the <c>Type0</c> font, its CIDFont, its descriptor, the subset of the font program and
/// the <c>ToUnicode</c> CMap (ISO 32000-2, 9.7 and 9.10.3).
/// </summary>
internal sealed class EmbeddedFontUsage
{
    // The entries of a bfchar section of a CMap (9.10.3)
    private const int MaxEntriesPerSection = 100;

    private readonly EmbeddedPdfFont _font;
    // The glyph identifiers of a font are below 65536 (the glyph count of the maxp table is 16-bit)
    private const int MaxRecordedGlyph = 65536;

    private readonly SortedSet<int> _glyphs = [];

    // A bit per glyph of _glyphs
    private readonly ulong[] _recorded = new ulong[MaxRecordedGlyph / 64];
    private readonly Dictionary<int, string> _texts = [];

    /// <summary>The glyphs of the texts that have a replacement text: the glyphs do not show the characters of the text (a text in small capitals).</summary>
    private readonly HashSet<int> _replacedGlyphs = [];

    private PdfReference? _cidFont;
    private PdfReference? _descriptor;
    private PdfReference? _fontFile;
    private PdfReference? _toUnicode;
    private PdfReference? _cidSet;
    private bool _writtenCidSet;
    private int _writtenVersion = -1;
    private int _version;
    private bool _embedAllGlyphs;

    public EmbeddedFontUsage(EmbeddedPdfFont font, PdfReference reference)
    {
        _font = font;
        Reference = reference;
    }

    /// <summary>Gets the reference to the <c>Type0</c> font dictionary.</summary>
    public PdfReference Reference { get; }

    /// <summary>
    /// Gets or sets a value indicating whether the font program is embedded whole: every glyph, and the text of every
    /// glyph of the character map in the <c>ToUnicode</c> CMap. The fonts of the default resources of an interactive form
    /// need it, so that viewers can show the text typed in a field (ISO 32000-2, 12.7.4.3), as well as the fonts whose
    /// license forbids subsetting.
    /// </summary>
    public bool EmbedAllGlyphs
    {
        get => _embedAllGlyphs;
        set
        {
            if (_embedAllGlyphs != value)
            {
                _embedAllGlyphs = value;
                _version++;
            }
        }
    }

    /// <summary>Records the glyphs of a shaped text.</summary>
    /// <returns><see langword="false"/> when a glyph already shows another text in the document: the text then needs a replacement text to be extracted.</returns>
    public bool Record(ShapedText text)
    {
        foreach (var glyph in text.Glyphs)
        {
            RecordGlyph(glyph.Glyph);
        }

        if (text.NeedsActualText)
        {
            foreach (var glyph in text.Glyphs)
            {
                if (_replacedGlyphs.Add(glyph.Glyph))
                {
                    _version++;
                }
            }
        }

        var consistent = true;
        foreach (var (glyph, value) in text.Mappings)
        {
            if (_texts.TryGetValue(glyph, out var existing))
            {
                consistent &= string.Equals(existing, value, StringComparison.Ordinal);
            }
            else
            {
                _texts.Add(glyph, value);
                _version++;
            }
        }

        return consistent;
    }

    /// <summary>Records the glyphs of a text that each show one of its characters, in its order (<see cref="EmbeddedPdfFont.ShowsCharacters"/>).</summary>
    /// <returns><see langword="false"/> when a glyph already shows another text in the document: the text then needs a replacement text to be extracted.</returns>
    public bool RecordCharacters(ReadOnlySpan<ShapedGlyph> glyphs, string text)
    {
        var consistent = true;
        for (var i = 0; i < glyphs.Length; i++)
        {
            var glyph = glyphs[i].Glyph;
            RecordGlyph(glyph);
            if (_texts.TryGetValue(glyph, out var existing))
            {
                consistent &= existing.Length == 1 && existing[0] == text[i];
            }
            else
            {
                _texts.Add(glyph, EmbeddedPdfFont.GetCharacterText(text[i]));
                _version++;
            }
        }

        return consistent;
    }

    private void RecordGlyph(int glyph)
    {
        // Most glyphs of a text were shown before: a bit says so without the search of the sorted set
        if ((uint)glyph < MaxRecordedGlyph)
        {
            ref var word = ref _recorded[glyph >> 6];
            var bit = 1UL << (glyph & 63);
            if ((word & bit) != 0)
                return;

            word |= bit;
        }

        if (_glyphs.Add(glyph))
        {
            _version++;
        }
    }

    /// <summary>Writes the font objects, when glyphs were added since they were written.</summary>
    public void Write(PdfDocument document)
    {
        // PDF/A-1 needs the CIDSet of the subsets (ISO 19005-1, 6.3.5); the other documents leave it out
        var writeCidSet = Conformance.PdfALevel.GetPart(document.PdfAConformance) == 1;
        if (_writtenVersion == _version && _writtenCidSet == writeCidSet)
            return;

        var face = _font.Face;
        var isCff = face.Outlines is FontOutlineKind.Cff or FontOutlineKind.Cff2;
        var glyphs = _embedAllGlyphs ? new SortedSet<int>(Enumerable.Range(0, face.GlyphCount)) : _glyphs;

        // A font embedded whole is not a subset: its name has no tag (9.6.4)
        var baseFont = _embedAllGlyphs ? _font.PostScriptName : CreateSubsetTag() + "+" + _font.PostScriptName;

        var program = isCff ? FontSubsetter.SubsetCff(face, glyphs, baseFont) : FontSubsetter.SubsetTrueType(face, glyphs);
        var fontFile = new PdfStream();
        fontFile.SetData(program);
        if (isCff)
        {
            fontFile.Dictionary[PdfNames.Subtype] = PdfName.Create("CIDFontType0C");
        }
        else
        {
            fontFile.Dictionary[PdfNames.Length1] = PdfInteger.Get(program.Length);
        }

        _fontFile = Set(document, _fontFile, fontFile);

        // The flags (9.8.2): fixed pitch, symbolic (the glyphs are not those of the standard Latin character set), italic
        var flags = 4;
        if (face.IsMonospaced)
        {
            flags |= 1;
        }

        if (face.IsItalic || _font.ItalicAngle != 0)
        {
            flags |= 64;
        }

        var descriptor = new PdfDictionary
        {
            [PdfNames.Type] = PdfNames.FontDescriptor,
            [PdfNames.FontName] = PdfName.Create(baseFont),
            [PdfNames.Flags] = PdfInteger.Get(flags),
            [PdfNames.FontBBox] = CreateFontBox(glyphs),
            [PdfNames.ItalicAngle] = PdfObjectFactory.Number(Math.Round(_font.ItalicAngle, 3, MidpointRounding.AwayFromZero)),
            [PdfNames.Ascent] = PdfObjectFactory.Number(Math.Round(_font.Ascent, MidpointRounding.AwayFromZero)),
            [PdfNames.Descent] = PdfObjectFactory.Number(Math.Round(_font.Descent, MidpointRounding.AwayFromZero)),
            [PdfNames.CapHeight] = PdfObjectFactory.Number(Math.Round(_font.CapHeight, MidpointRounding.AwayFromZero)),

            // The dominant vertical stem width is not in the font: an estimate from the weight
            [PdfNames.StemV] = PdfInteger.Get(50 + (int)Math.Round(Math.Pow(Math.Clamp(face.Weight, 1, 1000) / 65d, 2), MidpointRounding.AwayFromZero)),
            [isCff ? PdfNames.FontFile3 : PdfNames.FontFile2] = _fontFile,
        };
        if (writeCidSet)
        {
            // One bit for each CID, the high-order bit of the first byte for the CID 0 (9.8.3.3, Table 125): the CIDs
            // are the glyphs of the subset, the glyphs shown with the glyph 0 and the components of the composite glyphs
            var present = FontSubsetter.GetClosure(face, glyphs);
            var bits = new byte[(present.Max / 8) + 1];
            foreach (var cid in present)
            {
                bits[cid / 8] |= (byte)(0x80 >> (cid % 8));
            }

            var cidSet = new PdfStream();
            cidSet.SetData(bits);
            _cidSet = Set(document, _cidSet, cidSet);
            descriptor[PdfName.Create("CIDSet")] = _cidSet;
        }

        _descriptor = Set(document, _descriptor, descriptor);

        var cidFont = new PdfDictionary
        {
            [PdfNames.Type] = PdfNames.Font,
            [PdfNames.Subtype] = isCff ? PdfNames.CIDFontType0 : PdfNames.CIDFontType2,
            [PdfNames.BaseFont] = PdfName.Create(baseFont),
            [PdfNames.CIDSystemInfo] = new PdfDictionary
            {
                [PdfNames.Registry] = PdfString.FromText("Adobe"),
                [PdfNames.Ordering] = PdfString.FromText("Identity"),
                [PdfNames.Supplement] = PdfInteger.Get(0),
            },
            [PdfNames.FontDescriptor] = _descriptor,
            [PdfNames.W] = CreateWidths(glyphs),
        };
        if (!isCff)
        {
            cidFont[PdfNames.CIDToGIDMap] = PdfNames.Identity;
        }

        _cidFont = Set(document, _cidFont, cidFont);

        var toUnicode = new PdfStream();
        toUnicode.SetData(CreateToUnicode(glyphs));
        _toUnicode = Set(document, _toUnicode, toUnicode);

        document.Objects.Set(Reference, new PdfDictionary
        {
            [PdfNames.Type] = PdfNames.Font,
            [PdfNames.Subtype] = PdfNames.Type0,
            [PdfNames.BaseFont] = PdfName.Create(baseFont),
            [PdfNames.Encoding] = PdfNames.IdentityH,
            [PdfNames.DescendantFonts] = new PdfArray(_cidFont),
            [PdfNames.ToUnicode] = _toUnicode,
        });

        // Now that every object is written: a write that fails, as the program of the font can be malformed, is done again by
        // the next save, which fails too instead of leaving the font out
        _writtenVersion = _version;
        _writtenCidSet = writeCidSet;
    }

    /// <summary>
    /// Creates the box of the font: the one of its <c>head</c> table, which describes the default instance of a variable
    /// font; for the other instances, the box of the glyphs of the subset.
    /// </summary>
    private PdfArray CreateFontBox(SortedSet<int> glyphs)
    {
        var face = _font.Face;
        var box = (face.XMin, face.YMin, face.XMax, face.YMax);
        if (face.Instance is not null)
        {
            var isEmpty = true;
            using var scratch = new GlyphScratch(face.Data.Environment.CreateAllocator("Pdf"));
            foreach (var glyph in glyphs)
            {
                try
                {
                    if (!face.TryGetGlyphBounds(glyph, scratch, out var bounds))
                        continue;

                    box = isEmpty
                        ? (bounds.XMin, bounds.YMin, bounds.XMax, bounds.YMax)
                        : (Math.Min(box.XMin, bounds.XMin), Math.Min(box.YMin, bounds.YMin), Math.Max(box.XMax, bounds.XMax), Math.Max(box.YMax, bounds.YMax));
                    isEmpty = false;
                }
                catch (FontException)
                {
                    // A malformed glyph is empty in the subset
                }
            }
        }

        return PdfArray.FromNumbers(Scale(box.XMin), Scale(box.YMin), Scale(box.XMax), Scale(box.YMax));

        double Scale(int value) => Math.Round(_font.Scale(value), MidpointRounding.AwayFromZero);
    }

    /// <summary>Adds an object to a document, or replaces the one that was added before.</summary>
    internal static PdfReference Set(PdfDocument document, PdfReference? reference, PdfObject value)
    {
        if (reference is null)
            return document.Objects.Add(value);

        document.Objects.Set(reference, value);
        return reference;
    }

    /// <summary>Creates the tag of the name of a subset (9.6.4): six uppercase letters, from the glyphs of the subset.</summary>
    private string CreateSubsetTag()
    {
        var data = new byte[(_glyphs.Count * 4) + Encoding.UTF8.GetByteCount(_font.PostScriptName)];
        var position = 0;
        foreach (var glyph in _glyphs)
        {
            System.Buffers.Binary.BinaryPrimitives.WriteInt32BigEndian(data.AsSpan(position), glyph);
            position += 4;
        }

        Encoding.UTF8.GetBytes(_font.PostScriptName, data.AsSpan(position));
        var hash = SHA256.HashData(data);
        var tag = new char[6];
        for (var i = 0; i < tag.Length; i++)
        {
            tag[i] = (char)('A' + (hash[i] % 26));
        }

        return new string(tag);
    }

    /// <summary>Creates the widths of the glyphs (9.7.4.3): <c>[first [w1 w2 ...] ...]</c> for each range of consecutive glyphs.</summary>
    private PdfArray CreateWidths(SortedSet<int> glyphs)
    {
        var result = new PdfArray();
        PdfArray? range = null;
        var previous = -2;
        foreach (var glyph in glyphs)
        {
            if (range is null || glyph != previous + 1)
            {
                result.Add(PdfInteger.Get(glyph));
                range = new PdfArray();
                result.Add(range);
            }

            range.Add(PdfObjectFactory.Number(_font.GetWidth(glyph)));
            previous = glyph;
        }

        return result;
    }

    /// <summary>Creates the <c>ToUnicode</c> CMap of the glyphs whose text is known (9.10.3): the text they were shown for, or the character the character map of the font gives them (a font embedded whole, a text that does not match its glyphs and has a replacement text).</summary>
    private byte[] CreateToUnicode(SortedSet<int> glyphs)
    {
        var texts = _texts;
        if (_embedAllGlyphs || _replacedGlyphs.Any(glyph => !_texts.ContainsKey(glyph)))
        {
            // (PDF/UA needs the text of every glyph, even in a replaced text: ISO 14289-1, 7.21.7)
            texts = _embedAllGlyphs ? new Dictionary<int, string>(_font.GetCharacterTexts()) : _font.GetCharacterTexts().Where(entry => _replacedGlyphs.Contains(entry.Key)).ToDictionary();
            foreach (var (glyph, text) in _texts)
            {
                texts[glyph] = text;
            }
        }

        return CreateToUnicode(glyphs.Where(texts.ContainsKey).ToArray(), glyph => texts[glyph]);
    }

    /// <summary>Creates a <c>ToUnicode</c> CMap (9.10.3) of codes on two bytes.</summary>
    internal static byte[] CreateToUnicode(int[] entries, Func<int, string> getText)
    {
        var builder = new StringBuilder();
        builder.Append("/CIDInit /ProcSet findresource begin\n12 dict begin\nbegincmap\n");
        builder.Append("/CIDSystemInfo << /Registry (Adobe) /Ordering (UCS) /Supplement 0 >> def\n");
        builder.Append("/CMapName /Adobe-Identity-UCS def\n/CMapType 2 def\n");
        builder.Append("1 begincodespacerange\n<0000> <FFFF>\nendcodespacerange\n");

        for (var start = 0; start < entries.Length; start += MaxEntriesPerSection)
        {
            var count = Math.Min(MaxEntriesPerSection, entries.Length - start);
            builder.Append(count.ToString(CultureInfo.InvariantCulture)).Append(" beginbfchar\n");
            for (var i = start; i < start + count; i++)
            {
                builder.Append('<').Append(entries[i].ToString("X4", CultureInfo.InvariantCulture)).Append("> <");
                foreach (var c in getText(entries[i]))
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
}
