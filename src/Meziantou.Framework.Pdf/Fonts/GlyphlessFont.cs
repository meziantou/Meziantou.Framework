using System.Buffers.Binary;
using System.Text;
using Meziantou.Framework.Pdf.Objects;

namespace Meziantou.Framework.Pdf.Fonts;

/// <summary>
/// The fonts of the invisible text of a document: composite fonts (<c>Type0</c>, ISO 32000-2, 9.7) with one CID for each
/// text, which the <c>ToUnicode</c> CMap gives back. The glyphs of the font program are all blank and as wide as the em.
/// </summary>

internal sealed class GlyphlessFont
{
    // The tag of a subset (9.6.4), the same in every document: the glyphs are the same
    private const string BaseFont = "BLANKA+Invisible";

    // The CID 0 is the one of .notdef, which a text must not show
    private const int MaxTexts = 0xFFFE;

    private const int UnitsPerEm = 1000;

    private readonly List<Part> _parts = [];
    private readonly Dictionary<string, (Part Part, int Cid)> _cids = new(StringComparer.Ordinal);

    /// <summary>Gets the font and the CID of a text.</summary>
    public (PdfReference Font, int Cid) GetCid(PdfDocument document, string text)
    {
        if (!_cids.TryGetValue(text, out var value))
        {
            if (_parts.Count == 0 || _parts[^1].Texts.Count == MaxTexts)
            {
                _parts.Add(new Part(document.Objects.Add(new PdfDictionary())));
            }

            var part = _parts[^1];
            part.Texts.Add(text);
            value = (part, part.Texts.Count);
            _cids.Add(text, value);
        }

        return (value.Part.Reference, value.Cid);
    }

    /// <summary>Writes the font objects, when texts were added since they were written.</summary>
    public void Write(PdfDocument document)
    {
        // PDF/A-1 needs the CIDSet of the subsets (ISO 19005-1, 6.3.5); the other documents leave it out
        var writeCidSet = Conformance.PdfALevel.GetPart(document.PdfAConformance) == 1;
        foreach (var part in _parts)
        {
            part.Write(document, writeCidSet);
        }
    }

    private static byte[] CreateProgram(int glyphCount)
    {
        // The versions, the magic number, the em, the smallest readable size and the direction hint
        var head = new byte[54];
        BinaryPrimitives.WriteUInt32BigEndian(head, 0x00010000);
        BinaryPrimitives.WriteUInt32BigEndian(head.AsSpan(4), 0x00010000);
        BinaryPrimitives.WriteUInt32BigEndian(head.AsSpan(12), 0x5F0F3CF5);
        BinaryPrimitives.WriteUInt16BigEndian(head.AsSpan(18), UnitsPerEm);
        BinaryPrimitives.WriteUInt16BigEndian(head.AsSpan(46), 8);
        BinaryPrimitives.WriteInt16BigEndian(head.AsSpan(48), 2);

        // The version, the ascender, the descender, the largest advance, the slope of the caret and the number of metrics
        var hhea = new byte[36];
        BinaryPrimitives.WriteUInt32BigEndian(hhea, 0x00010000);
        BinaryPrimitives.WriteInt16BigEndian(hhea.AsSpan(4), 800);
        BinaryPrimitives.WriteInt16BigEndian(hhea.AsSpan(6), -200);
        BinaryPrimitives.WriteUInt16BigEndian(hhea.AsSpan(10), UnitsPerEm);
        BinaryPrimitives.WriteInt16BigEndian(hhea.AsSpan(18), 1);
        BinaryPrimitives.WriteUInt16BigEndian(hhea.AsSpan(34), 1);

        // The version, the number of glyphs and the number of zones
        var maxp = new byte[32];
        BinaryPrimitives.WriteUInt32BigEndian(maxp, 0x00010000);
        BinaryPrimitives.WriteUInt16BigEndian(maxp.AsSpan(4), (ushort)glyphCount);
        BinaryPrimitives.WriteUInt16BigEndian(maxp.AsSpan(14), 1);

        // The advance of the glyphs and the bearing of the first one, then the bearings of the others
        var hmtx = new byte[2 + (glyphCount * 2)];
        BinaryPrimitives.WriteUInt16BigEndian(hmtx, UnitsPerEm);

        // The glyphs are empty: their offsets are all 0. Some readers do not accept an empty table, so it has padding.
        (string Tag, byte[] Data)[] tables = [("glyf", new byte[4]), ("head", head), ("hhea", hhea), ("hmtx", hmtx), ("loca", new byte[(glyphCount + 1) * 2]), ("maxp", maxp)];

        // The search range of 6 tables: 16 times 4, the largest power of two that is not above 6
        var offset = 12 + (tables.Length * 16);
        var output = new byte[offset + tables.Sum(table => (table.Data.Length + 3) & ~3)];
        BinaryPrimitives.WriteUInt32BigEndian(output, 0x00010000);
        BinaryPrimitives.WriteUInt16BigEndian(output.AsSpan(4), (ushort)tables.Length);
        BinaryPrimitives.WriteUInt16BigEndian(output.AsSpan(6), 64);
        BinaryPrimitives.WriteUInt16BigEndian(output.AsSpan(8), 2);
        BinaryPrimitives.WriteUInt16BigEndian(output.AsSpan(10), (ushort)((tables.Length * 16) - 64));
        var headOffset = 0;
        var record = 12;
        foreach (var (tag, data) in tables)
        {
            var paddedLength = (data.Length + 3) & ~3;
            data.CopyTo(output, offset);
            Encoding.ASCII.GetBytes(tag, output.AsSpan(record));
            BinaryPrimitives.WriteUInt32BigEndian(output.AsSpan(record + 4), Checksum(output.AsSpan(offset, paddedLength)));
            BinaryPrimitives.WriteInt32BigEndian(output.AsSpan(record + 8), offset);
            BinaryPrimitives.WriteInt32BigEndian(output.AsSpan(record + 12), data.Length);
            if (data == head)
            {
                headOffset = offset;
            }

            offset += paddedLength;
            record += 16;
        }

        BinaryPrimitives.WriteUInt32BigEndian(output.AsSpan(headOffset + 8), 0xB1B0AFBA - Checksum(output));
        return output;
    }

    private static uint Checksum(ReadOnlySpan<byte> data)
    {
        uint sum = 0;
        for (var i = 0; i < data.Length; i += 4)
        {
            sum += BinaryPrimitives.ReadUInt32BigEndian(data[i..]);
        }

        return sum;
    }

    private sealed class Part(PdfReference reference)
    {
        private PdfReference? _fontFile;
        private PdfReference? _cidSet;
        private PdfReference? _descriptor;

        private PdfReference? _cidFont;
        private PdfReference? _toUnicode;
        private int _writtenCount;
        private bool _writtenCidSet;

        public PdfReference Reference { get; } = reference;

        /// <summary>Gets the texts: the one at an index has the CID after it.</summary>
        public List<string> Texts { get; } = [];

        public void Write(PdfDocument document, bool writeCidSet)
        {
            if (_writtenCount == Texts.Count && _writtenCidSet == writeCidSet)
                return;

            var program = CreateProgram(Texts.Count + 1);
            var fontFile = new PdfStream();
            fontFile.SetData(program);
            fontFile.Dictionary[PdfNames.Length1] = PdfInteger.Get(program.Length);
            _fontFile = EmbeddedFontUsage.Set(document, _fontFile, fontFile);

            var descriptor = new PdfDictionary
            {
                [PdfNames.Type] = PdfNames.FontDescriptor,
                [PdfNames.FontName] = PdfName.Create(BaseFont),
                [PdfNames.Flags] = PdfInteger.Get(4),
                [PdfNames.FontBBox] = PdfArray.FromNumbers(0, 0, 0, 0),
                [PdfNames.ItalicAngle] = PdfInteger.Get(0),
                [PdfNames.Ascent] = PdfInteger.Get(800),
                [PdfNames.Descent] = PdfInteger.Get(-200),
                [PdfNames.CapHeight] = PdfInteger.Get(800),
                [PdfNames.StemV] = PdfInteger.Get(80),
                [PdfNames.FontFile2] = _fontFile,
            };
            if (writeCidSet)
            {
                // One bit for each CID, the high-order bit of the first byte for the CID 0 (9.8.3.3)
                var bits = new byte[(Texts.Count / 8) + 1];
                for (var cid = 0; cid <= Texts.Count; cid++)
                {
                    bits[cid / 8] |= (byte)(0x80 >> (cid % 8));
                }

                var cidSet = new PdfStream();
                cidSet.SetData(bits);
                _cidSet = EmbeddedFontUsage.Set(document, _cidSet, cidSet);
                descriptor[PdfName.Create("CIDSet")] = _cidSet;
            }

            _descriptor = EmbeddedFontUsage.Set(document, _descriptor, descriptor);


            _cidFont = EmbeddedFontUsage.Set(document, _cidFont, new PdfDictionary
            {
                [PdfNames.Type] = PdfNames.Font,
                [PdfNames.Subtype] = PdfNames.CIDFontType2,
                [PdfNames.BaseFont] = PdfName.Create(BaseFont),
                [PdfNames.CIDSystemInfo] = new PdfDictionary
                {
                    [PdfNames.Registry] = PdfString.FromText("Adobe"),
                    [PdfNames.Ordering] = PdfString.FromText("Identity"),
                    [PdfNames.Supplement] = PdfInteger.Get(0),
                },
                [PdfNames.FontDescriptor] = _descriptor,
                [PdfName.Create("DW")] = PdfInteger.Get(UnitsPerEm),
                [PdfNames.CIDToGIDMap] = PdfNames.Identity,
            });

            var toUnicode = new PdfStream();
            toUnicode.SetData(EmbeddedFontUsage.CreateToUnicode([.. Enumerable.Range(1, Texts.Count)], cid => Texts[cid - 1]));
            _toUnicode = EmbeddedFontUsage.Set(document, _toUnicode, toUnicode);

            document.Objects.Set(Reference, new PdfDictionary
            {
                [PdfNames.Type] = PdfNames.Font,
                [PdfNames.Subtype] = PdfNames.Type0,
                [PdfNames.BaseFont] = PdfName.Create(BaseFont),
                [PdfNames.Encoding] = PdfNames.IdentityH,
                [PdfNames.DescendantFonts] = new PdfArray(_cidFont),
                [PdfNames.ToUnicode] = _toUnicode,
            });

            // Now that every object is written: a write that fails is done again by the next save
            _writtenCount = Texts.Count;
            _writtenCidSet = writeCidSet;
        }
    }
}
