using System.Buffers.Binary;
using System.Buffers;
using System.Collections.Frozen;
using System.Globalization;
using System.IO.Compression;
using System.Text;
using Meziantou.Framework.WebPlatform.Infra;

namespace Meziantou.Framework.WebPlatform.Unicode;

/// <summary>
/// The automatic hyphenation of a language (https://drafts.csswg.org/css-text-4/#hyphenation): Liang's algorithm
/// (https://tug.org/docs/liang/) with the patterns of hyph-utf8 (https://github.com/hyphenation/tex-hyphen) compiled by
/// <c>tools/Meziantou.Framework.WebPlatform.SpecGen</c> (<c>HyphenationGenerator</c>) into the embedded resources <c>Unicode/Hyphenation/*.hyph</c>, as Chrome
/// does on Android, Linux and ChromeOS, whose dictionaries come from the same patterns.
/// </summary>
/// <remarks>
/// <para>
/// The algorithm and the choices left to the user agent follow Chrome (<c>third_party/blink/renderer/platform/text/hyphenation.cc</c>,
/// <c>hyphenation/hyphenation_minikin.cc</c>, and the hyphenator of Android <c>hyphenation/hyphenator_aosp.cc</c>, Copyright (C) 2015
/// The Android Open Source Project, Apache License 2.0): the language fallbacks, the punctuation around a word, the limits of
/// <c>hyphenate-limit-chars: auto</c> (5 characters in the word, 2 before and 2 after the hyphen, and at least 3 after the
/// hyphen and at most 62 characters in the word for the patterns), and the capitalized words, which are not hyphenated in
/// English. The lengths are in UTF-16 code units, and the words with a character that is not a letter of the patterns are not
/// hyphenated.
/// </para>
/// <para>A dictionary is loaded on first use and is immutable: an instance is shared by the threads.</para>
/// </remarks>
internal sealed partial class HyphenationDictionary
{
    private const string ResourcePrefix = "Meziantou.Framework.WebPlatform.Unicode.Hyphenation.";
    private const byte FormatVersion = 2;

    // The greatest node count of a dictionary: the value offsets of the nodes are 16-bit, and the largest dictionary has about 60,000 nodes
    private const int MaxNodeCount = 1 << 20;

    // The limits of the hyphenator of Android (hyphenator_aosp.h): MIN_PREFIX, MIN_SUFFIX, and MAX_HYPHENATED_SIZE minus the
    // two word boundaries
    private const int PatternMinPrefix = 2;
    private const int PatternMinSuffix = 3;
    private const int MaxWordLength = 62;

    // https://drafts.csswg.org/css-text-4/#propdef-hyphenate-limit-chars: the values of auto (Chrome's hyphenation.h)
    private const int DefaultMinWordLength = 5;
    private const int DefaultMinPrefixLength = 2;
    private const int DefaultMinSuffixLength = 2;

    /// <summary>
    /// The language fallbacks of Chrome (<c>HyphenationMinikin::CreateLocaleFallbackMap</c>, from CLDR as compiled by Android): the
    /// dictionary of a locale, and the one used when the locale is exactly the key ("en" is en-us, "en-AU" is en-gb). Serbian is
    /// added (written in Cyrillic by default, CLDR likelySubtags).
    /// </summary>
    private static readonly FrozenDictionary<string, (string Locale, string? ExactMatch)> LocaleFallbacks = new Dictionary<string, (string, string?)>(StringComparer.OrdinalIgnoreCase)
    {
        // The English locales that fall back to en-US; the other English locales are en-gb, except "en" for the interoperability
        ["en-AS"] = ("en-us", null),
        ["en-GU"] = ("en-us", null),
        ["en-MH"] = ("en-us", null),
        ["en-MP"] = ("en-us", null),
        ["en-PR"] = ("en-us", null),
        ["en-UM"] = ("en-us", null),
        ["en-VI"] = ("en-us", null),
        ["en"] = ("en-gb", "en-us"),

        // German: the 1996 orthography by default; Liechtenstein uses the Swiss rules for the 1901 orthography
        ["de"] = ("de-1996", null),
        ["de-LI-1901"] = ("de-ch-1901", null),
        ["no"] = ("nb", null),
        ["mn"] = ("mn-cyrl", null),
        ["sr"] = ("sr-cyrl", null),

        // The Indic patterns are script-based
        ["und-Beng"] = ("bn", null),
        ["und-Deva"] = ("hi", null),
        ["und-Gujr"] = ("gu", null),
        ["und-Guru"] = ("pa", null),
        ["und-Knda"] = ("kn", null),
        ["und-Mlym"] = ("ml", null),
        ["und-Orya"] = ("or", null),
        ["und-Taml"] = ("ta", null),
        ["und-Telu"] = ("te", null),

        // The locales of dictionaries that do not fall back
        ["de-1901"] = ("de-1901", null),
        ["de-1996"] = ("de-1996", null),
        ["de-ch-1901"] = ("de-ch-1901", null),
        ["en-gb"] = ("en-gb", null),
        ["en-us"] = ("en-us", null),
        ["mn-cyrl"] = ("mn-cyrl", null),
        ["sr-cyrl"] = ("sr-cyrl", null),
        ["sr-latn"] = ("sr-latn", null),
    }.ToFrozenDictionary(StringComparer.OrdinalIgnoreCase);

    private readonly ushort[] _alphabet;
    private readonly byte[] _letters;

    // The trie in breadth-first order: the children of node i are the nodes _firstChildren[i] to _firstChildren[i + 1] - 1
    private readonly int[] _firstChildren;
    private readonly byte[] _edgeLetters;
    private readonly ushort[] _valueOffsets;
    private readonly byte[] _values;

    /// <summary>Reads a dictionary (see HyphenationGenerator for the format) and the value table of one of its variants.</summary>
    /// <exception cref="InvalidDataException">The data is not a valid dictionary.</exception>
    private HyphenationDictionary(string locale, Stream data, int variant)
    {
        Locale = locale;
        Span<byte> header = stackalloc byte[12];
        ReadExactly(data, header);
        var variantCount = header[1];
        var alphabetLength = BinaryPrimitives.ReadUInt16LittleEndian(header[2..]);
        var nodeCount = BinaryPrimitives.ReadInt32LittleEndian(header[4..]);
        var valueCount = BinaryPrimitives.ReadUInt16LittleEndian(header[8..]);
        if (header[0] != FormatVersion || (uint)variant >= variantCount || nodeCount is < 1 or > MaxNodeCount)
            throw new InvalidDataException("The hyphenation dictionary is invalid");

        Span<byte> buffer = stackalloc byte[1024];
        _alphabet = new ushort[alphabetLength];
        _letters = new byte[alphabetLength];
        for (var i = 0; i < alphabetLength; i++)
        {
            ReadExactly(data, buffer[..2]);
            _alphabet[i] = BinaryPrimitives.ReadUInt16LittleEndian(buffer);
        }

        ReadExactly(data, _letters);

        // The child counts: each node is a child of a node before it, and the root is not a child
        _firstChildren = new int[nodeCount + 1];
        var next = 1;
        for (var start = 0; start < nodeCount; start += buffer.Length)
        {
            var chunk = buffer[..Math.Min(buffer.Length, nodeCount - start)];
            ReadExactly(data, chunk);
            for (var i = 0; i < chunk.Length; i++)
            {
                if (next <= start + i && start + i > 0)
                    throw new InvalidDataException("The hyphenation dictionary is invalid");

                _firstChildren[start + i] = next;
                next += chunk[i];
            }
        }

        if (next != nodeCount)
            throw new InvalidDataException("The hyphenation dictionary is invalid");

        _firstChildren[nodeCount] = next;
        _edgeLetters = new byte[nodeCount];
        ReadExactly(data, _edgeLetters);

        // The value of each node: its number, then its offset in _values (0 for none)
        _valueOffsets = new ushort[nodeCount];
        for (var shift = 0; shift <= 8; shift += 8)
        {
            for (var start = 0; start < nodeCount; start += buffer.Length)
            {
                var chunk = buffer[..Math.Min(buffer.Length, nodeCount - start)];
                ReadExactly(data, chunk);
                for (var i = 0; i < chunk.Length; i++)
                {
                    _valueOffsets[start + i] |= (ushort)(chunk[i] << shift);
                }
            }
        }

        // The value tables of the variants before the one of the dictionary are skipped
        byte[]? values = null;
        for (var i = 0; i <= variant; i++)
        {
            ReadExactly(data, buffer[..2]);
            int length = BinaryPrimitives.ReadUInt16LittleEndian(buffer);
            if (i == variant)
            {
                // The offset 0 is no value
                values = new byte[length + 1];
                ReadExactly(data, values.AsSpan(1));
            }
            else
            {
                for (var remaining = length; remaining > 0; remaining -= buffer.Length)
                {
                    ReadExactly(data, buffer[..Math.Min(remaining, buffer.Length)]);
                }
            }
        }

        _values = values!;
        var offsets = new ushort[valueCount + 1];
        var offset = 1;
        for (var i = 1; i <= valueCount; i++)
        {
            if (offset + 2 > _values.Length || offset + 2 + _values[offset + 1] > _values.Length)
                throw new InvalidDataException("The hyphenation dictionary is invalid");

            offsets[i] = (ushort)offset;
            offset += 2 + _values[offset + 1];
        }

        if (offset != _values.Length)
            throw new InvalidDataException("The hyphenation dictionary is invalid");

        // The digits of the value of a node at depth d (a pattern of d letters) are before or after its letters: Hyphenate
        // writes them between the start of the pattern and its end
        var depths = new byte[nodeCount];
        for (var i = 0; i < nodeCount; i++)
        {
            var depth = (byte)Math.Min(depths[i] + 1, byte.MaxValue);
            depths.AsSpan(_firstChildren[i], _firstChildren[i + 1] - _firstChildren[i]).Fill(depth);
            var id = _valueOffsets[i];
            if (id > valueCount || (id != 0 && i == 0))
                throw new InvalidDataException("The hyphenation dictionary is invalid");

            _valueOffsets[i] = offsets[id];
            if (id != 0 && _values[offsets[id]] + _values[offsets[id] + 1] > depths[i] + 1)
                throw new InvalidDataException("The hyphenation dictionary is invalid");
        }

        // https://github.com/w3c/csswg-drafts/issues/5157: Chrome does not hyphenate the capitalized words in English
        HyphenatesCapitalizedWords = !locale.StartsWith("en", StringComparison.OrdinalIgnoreCase);

        static void ReadExactly(Stream stream, Span<byte> buffer)
        {
            try
            {
                stream.ReadExactly(buffer);
            }
            catch (EndOfStreamException ex)
            {
                throw new InvalidDataException("The hyphenation dictionary is truncated", ex);
            }
        }
    }

    /// <summary>The locale of the dictionary (e.g. <c>en-us</c>).</summary>
    public string Locale { get; }

    /// <summary>Whether the words that start with an uppercase letter are hyphenated.</summary>
    public bool HyphenatesCapitalizedWords { get; }

    /// <summary>
    /// Returns the hyphenator of a language (a BCP 47 language tag, matched case-insensitively with the fallbacks of Chrome,
    /// e.g. <c>en</c> is en-us, <c>de-DE</c> is de-1996, <c>pt-BR</c> is pt), or null when the language is empty or has no
    /// dictionary.
    /// </summary>
    public static HyphenationDictionary? Get(string? language)
    {
        if (string.IsNullOrEmpty(language))
            return null;

        // HyphenationMinikin::MapLocale: the mapped locale is mapped again until it does not change
        var locale = language;
        for (var i = 0; i < 4; i++)
        {
            var mapped = MapLocale(locale);
            if (string.Equals(mapped, locale, StringComparison.OrdinalIgnoreCase))
                break;

            locale = mapped;
        }

        return Registry.Indexes.TryGetValue(locale, out var index) ? Registry.Dictionaries[index].Value : null;
    }

    /// <summary>The locale of the dictionary of a locale: the fallback of the locale or of its prefixes, or its first subtag.</summary>
    private static string MapLocale(string locale)
    {
        var mapped = locale;
        while (true)
        {
            if (LocaleFallbacks.TryGetValue(mapped, out var fallback))
                return fallback.ExactMatch is not null && mapped.Length == locale.Length ? fallback.ExactMatch : fallback.Locale;

            var lastHyphen = mapped.LastIndexOf('-', StringComparison.Ordinal);
            if (lastHyphen <= 0)
                return mapped;

            mapped = mapped[..lastHyphen];
        }
    }

    /// <summary>
    /// Finds the automatic hyphenation opportunities of a word, as Chrome does (<c>Hyphenation::HyphenLocations</c>): sets
    /// <c>opportunities[i]</c> when the word may be hyphenated before <c>text[i]</c>, and returns whether there is one. The text
    /// is the content between two soft wrap opportunities: the leading spaces, opening punctuation and quotes and the trailing
    /// spaces, punctuation and controls are not part of the word.
    /// </summary>
    /// <param name="minWordLength">The minimum number of characters of the word, 0 for auto (<c>hyphenate-limit-chars</c>).</param>
    /// <param name="minPrefixLength">The minimum number of characters before the hyphen, 0 for auto.</param>
    /// <param name="minSuffixLength">The minimum number of characters after the hyphen, 0 for auto (the value before the hyphen when it is set).</param>
    public bool FindOpportunities(ReadOnlySpan<char> text, int minWordLength, int minPrefixLength, int minSuffixLength, Span<bool> opportunities)
    {
        // Hyphenation::SetLimits
        var prefix = minPrefixLength > 0 ? minPrefixLength : DefaultMinPrefixLength;
        var suffix = minSuffixLength > 0 ? minSuffixLength : minPrefixLength > 0 ? minPrefixLength : DefaultMinSuffixLength;
        var wordLength = Math.Max(minWordLength > 0 ? minWordLength : DefaultMinWordLength, prefix + suffix);

        // HyphenationMinikin::WordToHyphenate
        var start = 0;
        while (start < text.Length && Rune.DecodeFromUtf16(text[start..], out var rune, out var length) == OperationStatus.Done && IsLeadingCharacter(rune.Value))
        {
            start += length;
        }

        var end = text.Length;
        while (end > start && Rune.DecodeLastFromUtf16(text[start..end], out var rune, out var length) == OperationStatus.Done && IsTrailingCharacter(rune.Value))
        {
            end -= length;
        }

        // Hyphenation::ShouldHyphenateWord
        var word = text[start..end];
        if (word.Length < wordLength || word.Length > MaxWordLength)
            return false;

        if (!HyphenatesCapitalizedWords && Rune.DecodeFromUtf16(word, out var first, out _) == OperationStatus.Done && UnicodeProperties.GetGeneralCategory(first.Value) == UnicodeCategory.UppercaseLetter)
            return false;

        Span<bool> points = stackalloc bool[MaxWordLength];
        points = points[..word.Length];
        if (!Hyphenate(word, points))
            return false;

        var found = false;
        for (var i = prefix; i <= word.Length - suffix; i++)
        {
            if (points[i])
            {
                opportunities[start + i] = true;
                found = true;
            }
        }

        return found;

        // Character::TreatAsSpace, and the opening punctuation and the quotes (Line_Break OP and QU)
        static bool IsLeadingCharacter(int codePoint) => codePoint is ' ' or '\t' or '\n' or 0xA0 || CharacterProperties.GetLineBreakClass(codePoint) is LineBreakClass.OP or LineBreakClass.QU;

        // The space separators, the punctuation and the controls
        static bool IsTrailingCharacter(int codePoint) => UnicodeProperties.GetGeneralCategory(codePoint) is UnicodeCategory.SpaceSeparator or UnicodeCategory.Control
            or UnicodeCategory.ConnectorPunctuation or UnicodeCategory.DashPunctuation or UnicodeCategory.OpenPunctuation or UnicodeCategory.ClosePunctuation
            or UnicodeCategory.InitialQuotePunctuation or UnicodeCategory.FinalQuotePunctuation or UnicodeCategory.OtherPunctuation;
    }

    /// <summary>
    /// Liang's algorithm (Android's <c>Hyphenator::hyphenate</c>): sets <c>result[i]</c> when the patterns allow a hyphen before
    /// <c>word[i]</c>, at least 2 characters after the start of the word and 3 before its end. Returns false when the word
    /// cannot be hyphenated: too short or too long, or with a character that is not a letter of the patterns.
    /// </summary>
    internal bool Hyphenate(ReadOnlySpan<char> word, Span<bool> result)
    {
        result.Clear();
        if (word.Length < PatternMinPrefix + PatternMinSuffix || word.Length > MaxWordLength)
            return false;

        // The letters of the word between two word boundaries (0), lowercase (Hyphenator::alphabetLookup)
        Span<byte> letters = stackalloc byte[MaxWordLength + 2];
        letters = letters[..(word.Length + 2)];
        letters[0] = 0;
        letters[^1] = 0;
        for (var i = 0; i < word.Length; i++)
        {
            var index = _alphabet.AsSpan().BinarySearch((ushort)word[i]);
            if (index < 0)
                return false;

            letters[i + 1] = _letters[index];
        }

        // Hyphenator::hyphenateFromCodes: the values of the patterns that match at each position of the word, combined with
        // max; points[m] is the value before letters[m] (before word[m - 1])
        Span<byte> points = stackalloc byte[MaxWordLength + 3];
        points = points[..(letters.Length + 1)];
        points.Clear();
        for (var i = 0; i < letters.Length - 1; i++)
        {
            var node = 0;
            for (var j = i; j < letters.Length; j++)
            {
                node = FindChild(node, letters[j]);
                if (node < 0)
                    break;

                int offset = _valueOffsets[node];
                if (offset == 0)
                    continue;

                var position = i + _values[offset];
                var digits = _values.AsSpan(offset + 2, _values[offset + 1]);
                for (var k = 0; k < digits.Length; k++)
                {
                    if (digits[k] > points[position + k])
                    {
                        points[position + k] = digits[k];
                    }
                }
            }
        }

        // An odd value is a hyphenation opportunity
        for (var i = PatternMinPrefix; i <= word.Length - PatternMinSuffix; i++)
        {
            result[i] = (points[i + 1] & 1) != 0;
        }

        return true;
    }

    /// <summary>Returns the child of a node of the trie for a letter, or -1.</summary>
    private int FindChild(int node, byte letter)
    {
        var end = _firstChildren[node + 1];
        for (var child = _firstChildren[node]; child < end; child++)
        {
            var edge = _edgeLetters[child];
            if (edge == letter)
                return child;

            if (edge > letter)
                break;
        }

        return -1;
    }

    /// <summary>Reads a dictionary that is not compressed: the variant is the index of the value table of the dictionary.</summary>
    /// <exception cref="InvalidDataException">The data is not a valid dictionary.</exception>
    internal static HyphenationDictionary Read(string locale, Stream data, int variant) => new(locale, data, variant);

    private static HyphenationDictionary Load(string locale, string resource, int variant)
    {
        // Compressed with Deflate (GeneratorContext.WriteCompressedFile of tools/Meziantou.Framework.WebPlatform.SpecGen), which a
        // browser application can decompress: the trie is decompressed into its arrays
        using var stream = typeof(HyphenationDictionary).Assembly.GetManifestResourceStream(ResourcePrefix + resource + ".hyph") ?? throw new InvalidOperationException($"The hyphenation dictionary '{resource}' is missing");
        using var deflate = new DeflateStream(stream, CompressionMode.Decompress);
        return new HyphenationDictionary(locale, deflate, variant);
    }

    /// <summary>The dictionaries, loaded on first use (in a nested class: the tables of the generated part are initialized first).</summary>
    private static class Registry
    {
        public static readonly FrozenDictionary<string, int> Indexes = DictionaryNames.Index().ToFrozenDictionary(entry => entry.Item, entry => entry.Index, StringComparer.OrdinalIgnoreCase);

        public static readonly Lazy<HyphenationDictionary>[] Dictionaries = [.. DictionaryNames.Select((name, index) => new Lazy<HyphenationDictionary>(() => Load(name, DictionaryResources[index], DictionaryVariants[index]), LazyThreadSafetyMode.ExecutionAndPublication))];
    }
}
