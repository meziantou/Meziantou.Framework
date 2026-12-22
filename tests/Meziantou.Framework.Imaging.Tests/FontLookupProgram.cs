using System.Buffers.Binary;
using Meziantou.Framework.Imaging.CorpusGenerator.Common;

namespace Meziantou.Framework.Imaging.Tests;

/// <summary>
/// Writes the layout tables of a font from any bytes, for the tests that compare two ways to apply the lookups: valid
/// tables of a few lookups of every type, whose rules apply each other, and glyphs of every class. Random bytes seldom
/// make a rule that matches; these make many.
/// </summary>
internal ref struct FontLookupProgram
{
    /// <summary>
    /// The characters of the font, whose glyphs are the ones of the lookups: letters, marks, and the characters without
    /// visible form that a lookup passes over.
    /// </summary>
    public const string Characters = "ABCDa\u0301\u0308\u200D\u200C\u00AD\u034F ";

    // The glyphs of the characters, among those of FontSamples.Boxes
    private static ReadOnlySpan<byte> Glyphs => [2, 3, 4, 5, 8, 9, 10, 11, 12, 6, 7, 1];

    private const int MarkGlyph = 9;
    private const int SecondMarkGlyph = 10;

    private ReadOnlySpan<byte> _program;
    private bool _isPositioning;
    private int _lookupCount;

    /// <summary>Writes the tables: the character map, the classes of the glyphs, the substitutions and the positions.</summary>
    public static (string Tag, byte[] Data)[] Write(ReadOnlySpan<byte> program)
    {
        var writer = new FontLookupProgram { _program = program };
        var definitions = writer.WriteGlyphDefinitions();
        var substitutions = writer.WriteLayoutTable(isPositioning: false);
        return [("cmap", WriteCharacterMap()), ("GDEF", definitions), ("GSUB", substitutions), ("GPOS", writer.WriteLayoutTable(isPositioning: true))];
    }

    /// <summary>Makes a text of <see cref="Characters"/> from any bytes: a character, and how many times it is repeated.</summary>
    /// <param name="data">The bytes.</param>
    /// <param name="longRun">The number of characters of the longest runs.</param>
    public static string WriteText(ReadOnlySpan<byte> data, int longRun)
    {
        var text = new System.Text.StringBuilder();
        foreach (var value in data)
        {
            var count = (value >> 4) switch
            {
                15 => longRun,
                14 => longRun / 2,
                13 => 4,
                _ => 1,
            };
            text.Append(Characters[(value & 15) % Characters.Length], count);
        }

        return text.ToString();
    }

    private static byte[] WriteCharacterMap()
    {
        var characters = new SortedDictionary<int, byte>();
        for (var i = 0; i < Characters.Length; i++)
        {
            characters.Add(Characters[i], Glyphs[i]);
        }

        var writer = new FontWriter();
        writer.UInt16(0);
        writer.UInt16(1);
        writer.UInt16(3);
        writer.UInt16(10);
        writer.UInt32(12);
        writer.UInt16(12);
        writer.UInt16(0);
        writer.UInt32((uint)(16 + (characters.Count * 12)));
        writer.UInt32(0);
        writer.UInt32((uint)characters.Count);
        foreach (var (character, glyph) in characters)
        {
            writer.UInt32((uint)character);
            writer.UInt32((uint)character);
            writer.UInt32(glyph);
        }

        return writer.ToArray();
    }

    private int Read(int count)
    {
        if (_program.IsEmpty)
            return 0;

        var value = _program[0];
        _program = _program[1..];
        return value % count;
    }

    private int ReadGlyph() => Glyphs[Read(Glyphs.Length)];

    /// <summary>The class of each glyph, and the attachment class of the marks.</summary>
    private byte[] WriteGlyphDefinitions()
    {
        const int GlyphCount = 13;
        var writer = new FontWriter();
        writer.UInt16(1);
        writer.UInt16(0);
        writer.UInt16(12);
        writer.UInt16(0);
        writer.UInt16(0);
        writer.UInt16(12 + 6 + (GlyphCount * 2));
        for (var definition = 0; definition < 2; definition++)
        {
            writer.UInt16(1);
            writer.UInt16(0);
            writer.UInt16(GlyphCount);
            for (var glyph = 0; glyph < GlyphCount; glyph++)
            {
                // Most glyphs are bases, and the marks are marks.
                var isMark = glyph is MarkGlyph or SecondMarkGlyph;
                writer.UInt16(definition == 0 ? Read(8) switch { 1 => 2, 2 => 3, 3 => 0, _ => isMark ? 3 : 1 } : Read(3));
            }
        }

        return writer.ToArray();
    }

    private byte[] WriteLayoutTable(bool isPositioning)
    {
        _isPositioning = isPositioning;
        _lookupCount = 1 + Read(6);
        var featureLookups = 1 + Read(_lookupCount);
        var lookups = new List<byte[]>();
        for (var i = 0; i < _lookupCount; i++)
        {
            lookups.Add(WriteLookup());
        }

        // The header, the script list (the default script, whose default language system has the feature 0) at 10, the
        // feature list (a feature every script has, with the first lookups) at 30, then the lookup list.
        var writer = new FontWriter();
        writer.UInt16(1);
        writer.UInt16(0);
        writer.UInt16(10);
        writer.UInt16(30);
        writer.UInt16(42 + (featureLookups * 2));
        writer.UInt16(1);
        writer.Tag("DFLT");
        writer.UInt16(8);
        writer.UInt16(4);
        writer.UInt16(0);
        writer.UInt16(0);
        writer.UInt16(0xFFFF);
        writer.UInt16(1);
        writer.UInt16(0);
        writer.UInt16(1);
        writer.Tag(isPositioning ? "mark" : "ccmp");
        writer.UInt16(8);
        writer.UInt16(0);
        writer.UInt16(featureLookups);
        for (var i = 0; i < featureLookups; i++)
        {
            writer.UInt16(i);
        }

        WriteTables(writer, [lookups.Count], lookups);
        return writer.ToArray();
    }

    /// <summary>Writes fields, the offsets of tables from the first one, then the tables.</summary>
    private static void WriteTables(FontWriter writer, ReadOnlySpan<int> fields, List<byte[]> tables)
    {
        var offset = (fields.Length + tables.Count) * 2;
        foreach (var field in fields)
        {
            writer.UInt16(field);
        }

        foreach (var table in tables)
        {
            writer.UInt16(offset);
            offset += table.Length;
        }

        foreach (var table in tables)
        {
            writer.Bytes(table);
        }
    }

    private static byte[] WriteTables(ReadOnlySpan<int> fields, List<byte[]> tables)
    {
        var writer = new FontWriter();
        WriteTables(writer, fields, tables);
        return writer.ToArray();
    }

    private byte[] WriteLookup()
    {
        var type = _isPositioning ? Read(8) switch { 0 => 1, 1 or 2 => 2, 3 => 3, 4 => 4, 5 => 6, 6 => 7, _ => 8 } : Read(9) switch { 0 => 1, 1 or 2 => 2, 3 or 4 => 4, 5 => 5, 6 => 8, _ => 6 };
        int[] flags = [0, 0, 0x8, 0x8, 0x2, 0x4, 0x100, 0x1];
        var flag = flags[Read(flags.Length)];
        var subtables = new List<byte[]>();
        var count = 1 + (Read(4) / 3);
        for (var i = 0; i < count; i++)
        {
            subtables.Add((_isPositioning, type) switch
            {
                (_, 5 or 7) => WriteContext(isChained: false),
                (false, 6) or (true, 8) => WriteContext(isChained: true),
                (false, 1) => WriteSingleSubstitution(),
                (false, 2) => WriteMultipleSubstitution(),
                (false, 4) => WriteLigatures(),
                (false, _) => WriteReverseSubstitution(),
                (true, 1) => WriteSinglePositioning(),
                (true, 2) => WritePairPositioning(),
                (true, 3) => WriteCursiveAttachment(),
                _ => WriteMarkAttachment(),
            });
        }

        return WriteTables([type, flag, subtables.Count], subtables);
    }

    private int[] ReadGlyphs(int maximum)
    {
        var glyphs = new SortedSet<int>();
        var count = 1 + Read(maximum);
        for (var i = 0; i < count; i++)
        {
            glyphs.Add(ReadGlyph());
        }

        return [.. glyphs];
    }

    private static byte[] WriteCoverage(int[] glyphs)
    {
        var writer = new FontWriter();
        writer.UInt16(1);
        writer.UInt16(glyphs.Length);
        foreach (var glyph in glyphs)
        {
            writer.UInt16(glyph);
        }

        return writer.ToArray();
    }

    private byte[] WriteSingleSubstitution()
    {
        // The coverage table follows the glyphs that replace the ones it lists.
        var glyphs = ReadGlyphs(4);
        var writer = new FontWriter();
        writer.UInt16(2);
        writer.UInt16(6 + (glyphs.Length * 2));
        writer.UInt16(glyphs.Length);
        foreach (var _ in glyphs)
        {
            writer.UInt16(ReadGlyph());
        }

        writer.Bytes(WriteCoverage(glyphs));
        return writer.ToArray();
    }

    private byte[] WriteMultipleSubstitution()
    {
        var glyphs = ReadGlyphs(3);
        var sequences = new List<byte[]>();
        foreach (var _ in glyphs)
        {
            var sequence = new FontWriter();
            var length = Read(4);
            sequence.UInt16(length);
            for (var i = 0; i < length; i++)
            {
                sequence.UInt16(ReadGlyph());
            }

            sequences.Add(sequence.ToArray());
        }

        return WriteCoveredTables(glyphs, sequences);
    }

    /// <summary>Writes a subtable of the format 1 with a coverage table and one table per glyph it lists.</summary>
    private static byte[] WriteCoveredTables(int[] glyphs, List<byte[]> tables)
    {
        // The offset of the coverage table is the second field: it comes after the tables.
        var length = 6 + (tables.Count * 2);
        foreach (var table in tables)
        {
            length += table.Length;
        }

        return [.. WriteTables([1, length, tables.Count], tables), .. WriteCoverage(glyphs)];
    }

    private byte[] WriteLigatures()
    {
        var glyphs = ReadGlyphs(4);
        var sets = new List<byte[]>();
        foreach (var _ in glyphs)
        {
            var ligatures = new List<byte[]>();
            var count = 1 + Read(3);
            for (var i = 0; i < count; i++)
            {
                var ligature = new FontWriter();
                ligature.UInt16(ReadGlyph());
                var components = 1 + Read(4);
                ligature.UInt16(components);
                for (var j = 1; j < components; j++)
                {
                    ligature.UInt16(ReadGlyph());
                }

                ligatures.Add(ligature.ToArray());
            }

            sets.Add(WriteTables([ligatures.Count], ligatures));
        }

        return WriteCoveredTables(glyphs, sets);
    }

    /// <summary>A context of the format 3: a coverage table per glyph, then the lookups the rule applies.</summary>
    private byte[] WriteContext(bool isChained)
    {
        int[] counts = [isChained ? Read(3) : 0, 1 + Read(3), isChained ? Read(3) : 0];
        var coverages = new List<byte[]>();
        for (var i = 0; i < counts[0] + counts[1] + counts[2]; i++)
        {
            coverages.Add(WriteCoverage(ReadGlyphs(5)));
        }

        var records = Read(4);
        var fieldCount = (isChained ? 5 : 3) + coverages.Count + (records * 2);
        var offset = fieldCount * 2;
        var writer = new FontWriter();
        writer.UInt16(3);
        if (!isChained)
        {
            writer.UInt16(counts[1]);
            writer.UInt16(records);
        }

        var coverage = 0;
        for (var sequence = isChained ? 0 : 1; sequence < (isChained ? 3 : 2); sequence++)
        {
            if (isChained)
            {
                writer.UInt16(counts[sequence]);
            }

            for (var i = 0; i < counts[sequence]; i++)
            {
                writer.UInt16(offset);
                offset += coverages[coverage].Length;
                coverage++;
            }
        }

        if (isChained)
        {
            writer.UInt16(records);
        }

        for (var i = 0; i < records; i++)
        {
            writer.UInt16(Read(4));
            writer.UInt16(Read(_lookupCount));
        }

        foreach (var table in coverages)
        {
            writer.Bytes(table);
        }

        return writer.ToArray();
    }

    private byte[] WriteReverseSubstitution()
    {
        var glyphs = ReadGlyphs(4);
        var substitutes = new int[glyphs.Length];
        for (var i = 0; i < substitutes.Length; i++)
        {
            substitutes[i] = ReadGlyph();
        }

        int[] counts = [Read(3), Read(3)];
        var coverages = new List<byte[]> { WriteCoverage(glyphs) };
        for (var i = 0; i < counts[0] + counts[1]; i++)
        {
            coverages.Add(WriteCoverage(ReadGlyphs(5)));
        }

        var offset = (5 + counts[0] + counts[1] + substitutes.Length) * 2;
        var writer = new FontWriter();
        writer.UInt16(1);
        writer.UInt16(offset);
        offset += coverages[0].Length;
        var coverage = 1;
        foreach (var count in counts)
        {
            writer.UInt16(count);
            for (var i = 0; i < count; i++)
            {
                writer.UInt16(offset);
                offset += coverages[coverage].Length;
                coverage++;
            }
        }

        writer.UInt16(substitutes.Length);
        foreach (var substitute in substitutes)
        {
            writer.UInt16(substitute);
        }

        foreach (var table in coverages)
        {
            writer.Bytes(table);
        }

        return writer.ToArray();
    }

    private byte[] WriteSinglePositioning()
    {
        // The same placement and advance for every glyph.
        var glyphs = ReadGlyphs(4);
        var writer = new FontWriter();
        writer.UInt16(1);
        writer.UInt16(12);
        writer.UInt16(0x0007);
        writer.Int16(Read(256) - 128);
        writer.Int16(Read(256) - 128);
        writer.Int16(Read(256) - 128);
        writer.Bytes(WriteCoverage(glyphs));
        return writer.ToArray();
    }

    private byte[] WritePairPositioning()
    {
        // The advance of the first glyph and, for some subtables, the placement of the second one.
        var glyphs = ReadGlyphs(5);
        var secondFormat = Read(4) == 0 ? 0x0001 : 0;
        var sets = new List<byte[]>();
        foreach (var _ in glyphs)
        {
            var seconds = ReadGlyphs(4);
            var set = new FontWriter();
            set.UInt16(seconds.Length);
            foreach (var second in seconds)
            {
                set.UInt16(second);
                set.Int16(Read(256) - 128);
                if (secondFormat != 0)
                {
                    set.Int16(Read(256) - 128);
                }
            }

            sets.Add(set.ToArray());
        }

        var length = 10 + (sets.Count * 2);
        foreach (var set in sets)
        {
            length += set.Length;
        }

        return [.. WriteTables([1, length, 0x0004, secondFormat, sets.Count], sets), .. WriteCoverage(glyphs)];
    }

    private byte[] WriteCursiveAttachment()
    {
        var glyphs = ReadGlyphs(5);
        var anchors = 6 + (glyphs.Length * 4);
        var writer = new FontWriter();
        writer.UInt16(1);
        writer.UInt16(anchors + (glyphs.Length * 6));
        writer.UInt16(glyphs.Length);
        for (var i = 0; i < glyphs.Length; i++)
        {
            // One anchor for the entry and the exit of the glyph, or one of the two only.
            var kind = Read(4);
            writer.UInt16(kind == 1 ? 0 : anchors + (i * 6));
            writer.UInt16(kind == 2 ? 0 : anchors + (i * 6));
        }

        for (var i = 0; i < glyphs.Length; i++)
        {
            WriteAnchor(writer);
        }

        writer.Bytes(WriteCoverage(glyphs));
        return writer.ToArray();
    }

    private void WriteAnchor(FontWriter writer)
    {
        writer.UInt16(1);
        writer.Int16(Read(256) - 128);
        writer.Int16(Read(256) - 128);
    }

    /// <summary>The marks placed on a base or on a mark: one class of marks, one anchor each.</summary>
    private byte[] WriteMarkAttachment()
    {
        var marks = ReadGlyphs(3);
        var bases = ReadGlyphs(5);
        var markCoverage = WriteCoverage(marks);
        var baseCoverage = WriteCoverage(bases);
        var markArray = 12 + markCoverage.Length + baseCoverage.Length;
        var baseArray = markArray + 2 + (marks.Length * 10);
        var writer = new FontWriter();
        writer.UInt16(1);
        writer.UInt16(12);
        writer.UInt16(12 + markCoverage.Length);
        writer.UInt16(1);
        writer.UInt16(markArray);
        writer.UInt16(baseArray);
        writer.Bytes(markCoverage);
        writer.Bytes(baseCoverage);
        writer.UInt16(marks.Length);
        for (var i = 0; i < marks.Length; i++)
        {
            writer.UInt16(0);
            writer.UInt16(2 + (marks.Length * 4) + (i * 6));
        }

        for (var i = 0; i < marks.Length; i++)
        {
            WriteAnchor(writer);
        }

        writer.UInt16(bases.Length);
        for (var i = 0; i < bases.Length; i++)
        {
            writer.UInt16(2 + (bases.Length * 2) + (i * 6));
        }

        for (var i = 0; i < bases.Length; i++)
        {
            WriteAnchor(writer);
        }

        return writer.ToArray();
    }
}
