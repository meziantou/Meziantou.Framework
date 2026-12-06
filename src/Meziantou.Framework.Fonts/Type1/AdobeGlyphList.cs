using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;

namespace Meziantou.Framework.Fonts;

/// <summary>
/// Gives the characters of the glyph names of PostScript fonts (Type 1 and CFF fonts, AFM files, the simple fonts of PDF
/// documents): the Adobe Glyph List, the list of ITC Zapf Dingbats (vendored from adobe-type-tools/agl-aglfn, see
/// <c>THIRD-PARTY-NOTICES.md</c>), and the naming conventions of the Adobe Glyph List Specification (<c>uniXXXX</c>,
/// <c>uXXXX</c> to <c>uXXXXXX</c>, ligatures written with <c>_</c>, suffixes after a period).
/// </summary>
/// <remarks>The lists are loaded on first use. The members are thread-safe.</remarks>
/// <example>
/// <code xmlns:ref="urn:meziantou:file-referencer" ref:source="../../../tests/Meziantou.Framework.Imaging.Tests/FontTests.cs" ref:region="AdobeGlyphList_GlyphNames" ref:dedent="true">
/// // The text of the glyph names of PostScript fonts, such as the names of the characters of an AFM file
/// Assert.Equal("\u00E9", AdobeGlyphList.ToUnicode("eacute"));
/// Assert.Equal("ffi", AdobeGlyphList.ToUnicode("f_f_i")); // a ligature names its components
/// Assert.Equal("a", AdobeGlyphList.ToUnicode("a.sc")); // a variant has the characters of its base name
/// Assert.Equal("\u2701", AdobeGlyphList.ToUnicode("a1", zapfDingbats: true)); // the names of ITC Zapf Dingbats
///
/// // A character map maps one character to a glyph: a ligature or a variant has no character
/// Assert.True(AdobeGlyphList.TryGetCodePoint("uni20AC", out var euro));
/// Assert.Equal(0x20AC, euro);
/// Assert.False(AdobeGlyphList.TryGetCodePoint("f_f_i", out _));
/// </code>
/// </example>
public static class AdobeGlyphList
{
    private static readonly Lazy<GlyphTable> Standard = new(() => GlyphTable.Load("glyphlist.txt"));
    private static readonly Lazy<GlyphTable> ZapfDingbats = new(() => GlyphTable.Load("zapfdingbats.txt"));

    /// <summary>Gets the text of a glyph name, following the Adobe Glyph List Specification.</summary>
    /// <param name="name">The glyph name, such as <c>eacute</c>, <c>uni20AC</c>, <c>f_f_i</c> or <c>a.sc</c>.</param>
    /// <param name="zapfDingbats">Whether the font is ITC Zapf Dingbats, whose names (<c>a1</c>, ...) have their own list.</param>
    /// <returns>
    /// The text of the name, which can be several characters (a ligature, or a name of the list that maps to a sequence),
    /// or <see langword="null"/> when the name has no character.
    /// </returns>
    public static string? ToUnicode(string name, bool zapfDingbats = false)
    {
        ArgumentNullException.ThrowIfNull(name);
        if (zapfDingbats && ZapfDingbats.Value.TryGetText(name, out var dingbat))
            return dingbat;

        if (Standard.Value.TryGetText(name, out var text))
            return text;

        // A suffix after a period is a variant of the same characters ("a.sc")
        var period = name.IndexOf('.', StringComparison.Ordinal);
        if (period > 0)
            return ToUnicode(name[..period], zapfDingbats);

        // A ligature names its components ("f_f_i")
        if (name.Contains('_', StringComparison.Ordinal))
        {
            var builder = new StringBuilder();
            foreach (var component in name.Split('_'))
            {
                var value = ToUnicode(component, zapfDingbats);
                if (value is null)
                    return null;

                builder.Append(value);
            }

            return builder.ToString();
        }

        if (name.StartsWith("uni", StringComparison.Ordinal) && name.Length >= 7 && (name.Length - 3) % 4 == 0)
        {
            var builder = new StringBuilder();
            for (var i = 3; i < name.Length; i += 4)
            {
                if (!int.TryParse(name.AsSpan(i, 4), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out var value) || IsSurrogate(value))
                    return null;

                builder.Append((char)value);
            }

            return builder.ToString();
        }

        if (name is ['u', ..] && name.Length is >= 5 and <= 7 && int.TryParse(name.AsSpan(1), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out var codePoint) && IsScalarValue(codePoint))
            return char.ConvertFromUtf32(codePoint);

        return null;
    }

    /// <summary>Gets the character of a glyph name that names a single character.</summary>
    /// <param name="name">The glyph name, such as <c>eacute</c>, <c>uni20AC</c> or <c>u1F600</c>.</param>
    /// <param name="codePoint">The code point of the character.</param>
    /// <returns>
    /// <see langword="true"/> when the name is a name of the Adobe Glyph List that maps to one character, or a
    /// <c>uniXXXX</c> or <c>uXXXX</c> to <c>uXXXXXX</c> name (upper-case hexadecimal digits) of a Unicode scalar value.
    /// A ligature (<c>f_i</c>), a sequence of the list and a variant (<c>a.sc</c>) have no character, so that the character
    /// map of a font gives the glyph of the character itself.
    /// </returns>
    public static bool TryGetCodePoint(string name, out int codePoint)
    {
        ArgumentNullException.ThrowIfNull(name);
        if (Standard.Value.TryGetCharacters(name, out var text))
        {
            if (text.Length is 1 || (text.Length is 2 && char.IsSurrogatePair(text[0], text[1])))
            {
                codePoint = text.Length is 1 ? text[0] : char.ConvertToUtf32(text[0], text[1]);
                return true;
            }
        }
        else if (name.Length == 7 && name.StartsWith("uni", StringComparison.Ordinal) && TryParseUpperHex(name.AsSpan(3), out codePoint))
        {
            return !IsSurrogate(codePoint);
        }
        else if (name.Length is >= 5 and <= 7 && name[0] == 'u' && TryParseUpperHex(name.AsSpan(1), out codePoint))
        {
            return IsScalarValue(codePoint);
        }

        codePoint = 0;
        return false;
    }

    private static bool IsSurrogate(int value) => value is >= 0xD800 and <= 0xDFFF;

    private static bool IsScalarValue(int value) => value is >= 0 and <= 0x10FFFF && !IsSurrogate(value);

    /// <summary>Parses upper-case hexadecimal digits, the only ones the specification allows.</summary>
    private static bool TryParseUpperHex(ReadOnlySpan<char> text, out int value)
    {
        value = 0;
        foreach (var c in text)
        {
            if (c is not ((>= '0' and <= '9') or (>= 'A' and <= 'F')))
                return false;
        }

        return int.TryParse(text, NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out value);
    }

    /// <summary>
    /// A list of glyph names and their characters, searched in place: the names, sorted ordinally, are the ASCII bytes of
    /// one array and their characters the chars of another, rather than a dictionary of two strings per name. The text of a
    /// name becomes a string the first time <see cref="TryGetText"/> gives it, and is then shared.
    /// </summary>
    private sealed class GlyphTable
    {
        private readonly byte[] _names;
        private readonly int[] _nameEnds;
        private readonly char[] _characters;
        private readonly int[] _characterEnds;
        private readonly string?[] _texts;

        private GlyphTable(byte[] names, int[] nameEnds, char[] characters, int[] characterEnds)
        {
            _names = names;
            _nameEnds = nameEnds;
            _characters = characters;
            _characterEnds = characterEnds;
            _texts = new string?[nameEnds.Length];
        }

        public bool TryGetText(string name, [NotNullWhen(true)] out string? text)
        {
            var index = IndexOf(name);
            if (index < 0)
            {
                text = null;
                return false;
            }

            // Two threads can create the string of a name at the same time: the strings are equal, either one is kept
            text = Volatile.Read(ref _texts[index]);
            if (text is null)
            {
                text = new string(GetCharacters(index));
                Volatile.Write(ref _texts[index], text);
            }

            return true;
        }

        public bool TryGetCharacters(string name, out ReadOnlySpan<char> characters)
        {
            var index = IndexOf(name);
            characters = index < 0 ? default : GetCharacters(index);
            return index >= 0;
        }

        private ReadOnlySpan<char> GetCharacters(int index)
        {
            var start = index is 0 ? 0 : _characterEnds[index - 1];
            return _characters.AsSpan(start, _characterEnds[index] - start);
        }

        private int IndexOf(string name)
        {
            var low = 0;
            var high = _nameEnds.Length - 1;
            while (low <= high)
            {
                var middle = low + ((high - low) >> 1);
                var start = middle is 0 ? 0 : _nameEnds[middle - 1];
                var comparison = Compare(_names.AsSpan(start, _nameEnds[middle] - start), name);
                if (comparison == 0)
                    return middle;

                if (comparison < 0)
                {
                    low = middle + 1;
                }
                else
                {
                    high = middle - 1;
                }
            }

            return -1;
        }

        // The ordinal order of strings: the bytes of a name of the lists are its ASCII characters
        private static int Compare(ReadOnlySpan<byte> entry, ReadOnlySpan<char> name)
        {
            var length = Math.Min(entry.Length, name.Length);
            for (var i = 0; i < length; i++)
            {
                var difference = entry[i] - name[i];
                if (difference != 0)
                    return difference;
            }

            return entry.Length - name.Length;
        }

        /// <summary>Reads a list: lines of a name and code points separated by a semicolon, and comments that start with <c>#</c>.</summary>
        public static GlyphTable Load(string fileName)
        {
            byte[] data;
            using (var stream = CompressedResource.Open(typeof(AdobeGlyphList).Assembly, "Meziantou.Framework.Fonts.Type1." + fileName))
            {
                data = new byte[stream.Length];
                stream.ReadExactly(data);
            }

            // The names stay in the bytes of the file until they are sorted
            var entries = new List<Entry>(4400);
            var characters = new List<char>(4500);
            Span<char> buffer = stackalloc char[2];
            var position = 0;
            while (position < data.Length)
            {
                var lineLength = data.AsSpan(position).IndexOf((byte)'\n');
                if (lineLength < 0)
                    lineLength = data.Length - position;

                var line = data.AsSpan(position, lineLength).TrimEnd((byte)'\r');
                var separator = line.IndexOf((byte)';');
                if (line is not ([] or [(byte)'#', ..]) && separator > 0)
                {
                    var start = characters.Count;
                    var values = line[(separator + 1)..];
                    foreach (var range in values.Split((byte)' '))
                    {
                        if (values[range] is { IsEmpty: false } value)
                        {
                            var rune = new Rune(int.Parse(value, NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture));
                            characters.AddRange(buffer[..rune.EncodeToUtf16(buffer)]);
                        }
                    }

                    entries.Add(new Entry(entries.Count, position, separator, start, characters.Count - start));
                }

                position += lineLength + 1;
            }

            // Sorted ordinally, then by position in the file: the first of two lines with the same name applies
            entries.Sort((x, y) => data.AsSpan(x.NameStart, x.NameLength).SequenceCompareTo(data.AsSpan(y.NameStart, y.NameLength)) is var comparison and not 0 ? comparison : x.Index.CompareTo(y.Index));
            var unique = new List<Entry>(entries.Count);
            foreach (var entry in entries)
            {
                if (unique.Count is 0 || !data.AsSpan(entry.NameStart, entry.NameLength).SequenceEqual(data.AsSpan(unique[^1].NameStart, unique[^1].NameLength)))
                {
                    unique.Add(entry);
                }
            }

            var names = new byte[unique.Sum(entry => entry.NameLength)];
            var nameEnds = new int[unique.Count];
            var sortedCharacters = new char[unique.Sum(entry => entry.CharactersLength)];
            var characterEnds = new int[unique.Count];
            var allCharacters = CollectionsMarshal.AsSpan(characters);
            var nameEnd = 0;
            var characterEnd = 0;
            for (var i = 0; i < unique.Count; i++)
            {
                var entry = unique[i];
                data.AsSpan(entry.NameStart, entry.NameLength).CopyTo(names.AsSpan(nameEnd));
                nameEnd += entry.NameLength;
                nameEnds[i] = nameEnd;
                allCharacters.Slice(entry.CharactersStart, entry.CharactersLength).CopyTo(sortedCharacters.AsSpan(characterEnd));
                characterEnd += entry.CharactersLength;
                characterEnds[i] = characterEnd;
            }

            return new GlyphTable(names, nameEnds, sortedCharacters, characterEnds);
        }

        [StructLayout(LayoutKind.Auto)]
        private readonly record struct Entry(int Index, int NameStart, int NameLength, int CharactersStart, int CharactersLength);
    }
}
