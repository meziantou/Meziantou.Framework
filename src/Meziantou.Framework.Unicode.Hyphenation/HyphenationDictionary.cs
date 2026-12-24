using System.Buffers.Binary;
using System.Collections.Frozen;
using System.Diagnostics.CodeAnalysis;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace Meziantou.Framework;

/// <summary>
/// The hyphenation dictionary of a language: finds where a word can be hyphenated with Liang's algorithm
/// (https://tug.org/docs/liang/) and the patterns of hyph-utf8 (https://github.com/hyphenation/tex-hyphen), compiled into
/// the embedded resources of the package.
/// </summary>
/// <remarks>
/// <para>
/// The algorithm and the choices left to the implementation follow the hyphenation of Chrome on Android, Linux and ChromeOS,
/// whose dictionaries come from the same patterns (<c>third_party/blink/renderer/platform/text/hyphenation/hyphenation_minikin.cc</c>,
/// and the hyphenator of Android <c>hyphenation/hyphenator_aosp.cc</c>, Copyright (C) 2015 The Android Open Source Project,
/// Apache License 2.0): the language fallbacks, at least 2 characters before the hyphen and 3 after it, at most 62
/// characters in the word, and the capitalized words, which Chrome does not hyphenate in English
/// (<see cref="HyphenatesCapitalizedWords"/>). The lengths are in UTF-16 code units, and the words with a character that is
/// not a letter of the patterns are not hyphenated.
/// </para>
/// <para>
/// Unlike the hyphenation of Chrome, a word is never hyphenated before a character that extends the grapheme cluster before
/// it: a combining mark, U+200C ZERO WIDTH NON-JOINER or U+200D ZERO WIDTH JOINER. The patterns of some languages, such as
/// Tamil, allow a hyphen on both sides of U+200C.
/// </para>
/// <para>
/// A dictionary is loaded on first use and is immutable: an instance can be used by several threads at the same time. It is
/// read in place, in the memory of the embedded resource (or in one pinned copy when the resource stream does not expose its
/// memory), so that the trie takes no memory of the managed heap.
/// </para>
/// </remarks>
public sealed partial class HyphenationDictionary
{
    private const string ResourcePrefix = "Meziantou.Framework.Unicode.Hyphenation.";
    private const byte FormatVersion = 4;
    private const int HeaderLength = 16;

    // The greatest node count of a dictionary: the first children of the nodes are 16-bit, and the largest dictionary has about 58,000 nodes
    private const int MaxNodeCount = ushort.MaxValue;

    // The limits of the hyphenator of Android (hyphenator_aosp.h): MIN_PREFIX, MIN_SUFFIX, and MAX_HYPHENATED_SIZE minus the
    // two word boundaries
    private const int PatternMinPrefix = 2;
    private const int PatternMinSuffix = 3;

    /// <summary>The longest word that is hyphenated, in UTF-16 code units.</summary>
    public const int MaxWordLength = 62;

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

    private static readonly FrozenDictionary<string, (string Locale, string? ExactMatch)>.AlternateLookup<ReadOnlySpan<char>> LocaleFallbackLookup = LocaleFallbacks.GetAlternateLookup<ReadOnlySpan<char>>();

    /// <summary>The length of the longest locale of <see cref="LocaleFallbacks"/>: the longer prefixes of a language tag are not looked up.</summary>
    private static readonly int MaxLocaleFallbackLength = LocaleFallbacks.Keys.Max(key => key.Length);

    // The memory that holds the data: the resource stream or the pinned array, which keeps the data alive
    private readonly object _owner;
    private readonly ushort* _alphabet;
    private readonly byte* _letters;
    private readonly int _alphabetLength;

    // The letters from this one extend the grapheme cluster before them: there is no opportunity before them
    private readonly byte _firstExtendingLetter;

    // The trie in breadth-first order: the children of node i are the nodes _firstChildren[i] to _firstChildren[i + 1] - 1.
    // Each node has the offset of its value in _values (0 for none) and the letter of the edge from its parent.
    private readonly ushort* _firstChildren;
    private readonly ushort* _valueOffsets;
    private readonly byte* _edgeLetters;
    private readonly byte* _values;

    /// <summary>Reads a dictionary in place (see HyphenationGenerator for the format) with the value table of one of its variants.</summary>
    /// <param name="owner">The object that keeps the memory of the data alive and in place.</param>
    /// <exception cref="InvalidDataException">The data is not a valid dictionary.</exception>
    private HyphenationDictionary(string locale, object owner, byte* pointer, int length, int variant)
    {
        Locale = locale;
        _owner = owner;
        var data = unsafe(new ReadOnlySpan<byte>(pointer, length));
        if (data.Length < HeaderLength)
            throw CreateInvalidDataException();

        var variantCount = data[1];
        _alphabetLength = BinaryPrimitives.ReadUInt16LittleEndian(data[2..]);
        var nodeCount = BinaryPrimitives.ReadInt32LittleEndian(data[4..]);
        int valuesLength = BinaryPrimitives.ReadUInt16LittleEndian(data[8..]);
        _firstExtendingLetter = data[10];
        if (data[0] != FormatVersion || (uint)variant >= variantCount || nodeCount is < 1 or > MaxNodeCount || valuesLength < 1 || _firstExtendingLetter < 1)
            throw CreateInvalidDataException();

        // The sections, each aligned on 4 bytes
        var lettersOffset = HeaderLength + (2 * _alphabetLength);
        var firstChildrenOffset = Align(lettersOffset + _alphabetLength);
        var valueOffsetsOffset = Align(firstChildrenOffset + (2 * (nodeCount + 1)));
        var edgeLettersOffset = Align(valueOffsetsOffset + (2 * nodeCount));
        var valuesOffset = Align(edgeLettersOffset + nodeCount);
        if (data.Length != valuesOffset + (variantCount * valuesLength))
            throw CreateInvalidDataException();

        var firstChildren = unsafe(MemoryMarshal.Cast<byte, ushort>(data.Slice(firstChildrenOffset, 2 * (nodeCount + 1))));
        var valueOffsets = unsafe(MemoryMarshal.Cast<byte, ushort>(data.Slice(valueOffsetsOffset, 2 * nodeCount)));
        var values = data.Slice(valuesOffset + (variant * valuesLength), valuesLength);

        // Each node is a child of a node before it, and the root is not a child: the lookups read only the nodes of the trie
        if (firstChildren[0] != 1 || firstChildren[nodeCount] != nodeCount)
            throw CreateInvalidDataException();

        for (var i = 1; i <= nodeCount; i++)
        {
            if (firstChildren[i] < firstChildren[i - 1] || (firstChildren[i] <= i && i < nodeCount))
                throw CreateInvalidDataException();
        }

        // The digits of the value of a node at depth d (a pattern of d letters) are before or after its letters: Hyphenate
        // writes them between the start of the pattern and its end. The nodes of a depth are the children of the nodes of
        // the depth before.
        if (valueOffsets[0] != 0)
            throw CreateInvalidDataException();

        var depth = 0;
        for (int start = 0, end = 1; start < nodeCount; start = firstChildren[start], end = firstChildren[end], depth++)
        {
            for (var i = start; i < end; i++)
            {
                int offset = valueOffsets[i];
                if (offset != 0 && (offset + 2 > values.Length || offset + 2 + values[offset + 1] > values.Length || values[offset] + values[offset + 1] > depth + 1))
                    throw CreateInvalidDataException();
            }
        }

        unsafe
        {
            _alphabet = (ushort*)(pointer + HeaderLength);
            _letters = pointer + lettersOffset;
            _firstChildren = (ushort*)(pointer + firstChildrenOffset);
            _valueOffsets = (ushort*)(pointer + valueOffsetsOffset);
            _edgeLetters = pointer + edgeLettersOffset;
            _values = pointer + valuesOffset + (variant * valuesLength);
        }

        // https://github.com/w3c/csswg-drafts/issues/5157: Chrome does not hyphenate the capitalized words in English
        HyphenatesCapitalizedWords = !locale.StartsWith("en", StringComparison.OrdinalIgnoreCase);

        static int Align(int offset) => (offset + 3) & ~3;
    }

    /// <summary>Gets the locale of the dictionary, in lowercase (e.g. <c>en-us</c>).</summary>
    public string Locale { get; }

    /// <summary>Gets a value indicating whether the words that start with an uppercase letter are hyphenated: they are not in English.</summary>
    public bool HyphenatesCapitalizedWords { get; }

    /// <summary>Gets the locales of the dictionaries of the package, in lowercase (e.g. <c>de-1996</c>, <c>en-us</c>, <c>fr</c>).</summary>
    public static IReadOnlyList<string> SupportedLanguages => Registry.Languages;

    /// <summary>
    /// Returns the dictionary of a language, or <see langword="null"/> when the language is empty or has no dictionary.
    /// </summary>
    /// <param name="language">
    /// A BCP 47 language tag, matched case-insensitively with the fallbacks of Chrome: <c>en</c> is en-us, <c>en-AU</c> is
    /// en-gb, <c>de-DE</c> is de-1996, <c>pt-BR</c> is pt.
    /// </param>
    /// <returns>The dictionary of the language, or <see langword="null"/>.</returns>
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

    /// <summary>Gets the dictionary of a language.</summary>
    /// <param name="language">A BCP 47 language tag (see <see cref="Get(string?)"/>).</param>
    /// <param name="dictionary">The dictionary of the language, or <see langword="null"/>.</param>
    /// <returns><see langword="true"/> when the language has a dictionary.</returns>
    public static bool TryGet(string? language, [NotNullWhen(true)] out HyphenationDictionary? dictionary)
    {
        dictionary = Get(language);
        return dictionary is not null;
    }

    /// <summary>The locale of the dictionary of a locale: the fallback of the locale or of its prefixes, or its first subtag.</summary>
    private static string MapLocale(string locale)
    {
        // The prefixes are spans, and only the ones that can be a locale of the fallbacks are looked up, so a long language
        // tag with many subtags is mapped in linear time
        var mapped = locale.AsSpan();
        while (true)
        {
            if (mapped.Length <= MaxLocaleFallbackLength && LocaleFallbackLookup.TryGetValue(mapped, out var fallback))
                return fallback.ExactMatch is not null && mapped.Length == locale.Length ? fallback.ExactMatch : fallback.Locale;

            var lastHyphen = mapped.LastIndexOf('-');
            if (lastHyphen <= 0)
                return mapped.Length == locale.Length ? locale : mapped.ToString();

            mapped = mapped[..lastHyphen];
        }
    }

    /// <summary>Finds the positions where a word can be hyphenated.</summary>
    /// <param name="word">The word, without the punctuation and the spaces around it. The letters are matched in any case.</param>
    /// <param name="breakPositions">
    /// The buffer that receives the positions, in increasing order: a position is the index of the UTF-16 code unit of
    /// <paramref name="word"/> before which a hyphen can be inserted. A buffer of the length of the word is always large enough.
    /// </param>
    /// <returns>
    /// The number of positions written; 0 when the word cannot be hyphenated: shorter than 5 or longer than
    /// <see cref="MaxWordLength"/> UTF-16 code units, or with a character that is not a letter of the patterns.
    /// </returns>
    /// <exception cref="ArgumentException"><paramref name="breakPositions"/> is too small for the positions of the word.</exception>
    /// <remarks>
    /// The positions are at least 2 code units after the start of the word and 3 before its end, and never before a combining
    /// mark, U+200C or U+200D. <see cref="HyphenatesCapitalizedWords"/> is not applied: the caller decides whether a capitalized word is hyphenated.
    /// </remarks>
    public int Hyphenate(ReadOnlySpan<char> word, Span<int> breakPositions)
    {
        Span<bool> points = stackalloc bool[MaxWordLength];
        if (word.Length > MaxWordLength || !Hyphenate(word, points[..word.Length]))
            return 0;

        var count = 0;
        for (var i = 0; i < word.Length; i++)
        {
            if (points[i])
            {
                if (count >= breakPositions.Length)
                    throw new ArgumentException("The buffer is too small for the positions of the word", nameof(breakPositions));

                breakPositions[count++] = i;
            }
        }

        return count;
    }

    /// <summary>
    /// Finds where a word can be hyphenated (Liang's algorithm, Android's <c>Hyphenator::hyphenate</c>): sets <c>result[i]</c>
    /// when the patterns allow a hyphen before <c>word[i]</c>, and clears the other elements.
    /// </summary>
    /// <param name="word">The word, without the punctuation and the spaces around it. The letters are matched in any case.</param>
    /// <param name="result">The buffer that receives the hyphenation points; its length must be at least the length of the word.</param>
    /// <returns>
    /// <see langword="false"/> when the word cannot be hyphenated: shorter than 5 or longer than <see cref="MaxWordLength"/>
    /// UTF-16 code units, or with a character that is not a letter of the patterns.
    /// </returns>
    /// <exception cref="ArgumentException"><paramref name="result"/> is shorter than <paramref name="word"/>.</exception>
    /// <remarks>The points are at least 2 code units after the start of the word and 3 before its end, and never before a combining mark, U+200C or U+200D.</remarks>
    public bool Hyphenate(ReadOnlySpan<char> word, Span<bool> result)
    {
        if (result.Length < word.Length)
            throw new ArgumentException("The buffer is shorter than the word", nameof(result));

        result.Clear();
        if (word.Length < PatternMinPrefix + PatternMinSuffix || word.Length > MaxWordLength)
            return false;

        // The letters of the word between two word boundaries (0), lowercase (Hyphenator::alphabetLookup)
        Span<byte> letters = stackalloc byte[MaxWordLength + 2];
        letters = letters[..(word.Length + 2)];
        letters[0] = 0;
        letters[^1] = 0;
        var alphabet = unsafe(new ReadOnlySpan<ushort>(_alphabet, _alphabetLength));
        for (var i = 0; i < word.Length; i++)
        {
            var index = alphabet.BinarySearch((ushort)word[i]);
            if (index < 0)
                return false;

            letters[i + 1] = unsafe(_letters[index]);
        }

        // Hyphenator::hyphenateFromCodes: the values of the patterns that match at each position of the word, combined with
        // max; points[m] is the value before letters[m] (before word[m - 1])
        Span<byte> points = stackalloc byte[MaxWordLength + 3];
        points = points[..(letters.Length + 1)];
        points.Clear();
        unsafe
        {
            // The data was validated when the dictionary was read: the children of a node and the values are in the data, and
            // the digits of a value are in points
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
                    var digits = new ReadOnlySpan<byte>(_values + offset + 2, _values[offset + 1]);
                    for (var k = 0; k < digits.Length; k++)
                    {
                        if (digits[k] > points[position + k])
                        {
                            points[position + k] = digits[k];
                        }
                    }
                }
            }
        }

        // An odd value is a hyphenation opportunity, unless the letter after it extends the grapheme cluster before it
        for (var i = PatternMinPrefix; i <= word.Length - PatternMinSuffix; i++)
        {
            result[i] = (points[i + 1] & 1) != 0 && letters[i + 1] < _firstExtendingLetter;
        }

        return true;
    }

    /// <summary>Returns the child of a node of the trie for a letter, or -1.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private int FindChild(int node, byte letter)
    {
        unsafe
        {
            int end = _firstChildren[node + 1];
            for (int child = _firstChildren[node]; child < end; child++)
            {
                var edge = _edgeLetters[child];
                if (edge == letter)
                    return child;

                if (edge > letter)
                    break;
            }
        }

        return -1;
    }

    /// <summary>Reads a copy of a dictionary: the variant is the index of the value table of the dictionary.</summary>
    /// <exception cref="InvalidDataException">The data is not a valid dictionary.</exception>
    internal static HyphenationDictionary Read(string locale, Stream data, int variant)
    {
        var copy = GC.AllocateArray<byte>(checked((int)(data.Length - data.Position)), pinned: true);
        data.ReadExactly(copy);
        return FromPinnedArray(locale, copy, variant);
    }

    // The resource is mapped with the assembly, so the stream gives the address of its bytes and the dictionary is read there,
    // for as long as the assembly is loaded: the stream is kept only to tie its lifetime to the dictionary. A stream that does
    // not give an address, or a big-endian process, reads a copy, in memory that the GC does not move.
    private static HyphenationDictionary Load(string locale, string resource, int variant)
    {
        var stream = typeof(HyphenationDictionary).Assembly.GetManifestResourceStream(ResourcePrefix + resource + ".hyph") ?? throw new InvalidOperationException($"The hyphenation dictionary '{resource}' is missing");
        if (stream is UnmanagedMemoryStream unmanaged && BitConverter.IsLittleEndian)
        {
            unsafe
            {
                return new HyphenationDictionary(locale, unmanaged, unmanaged.PositionPointer, checked((int)(unmanaged.Length - unmanaged.Position)), variant);
            }
        }

        using (stream)
        {
            return Read(locale, stream, variant);
        }
    }

    // The array is allocated on the pinned object heap and kept alive by the dictionary, so its address stays valid for as long
    // as the dictionary reads it
    private static HyphenationDictionary FromPinnedArray(string locale, byte[] data, int variant)
    {
        if (!BitConverter.IsLittleEndian)
        {
            ReverseEndianness(data);
        }

        return new HyphenationDictionary(locale, data, unsafe((byte*)Unsafe.AsPointer(ref MemoryMarshal.GetArrayDataReference(data))), data.Length, variant);
    }

    // The 16-bit fields of the data, in the byte order of the process: the alphabet, the first children and the value offsets
    private static void ReverseEndianness(Span<byte> data)
    {
        if (data.Length < HeaderLength)
            return;

        var alphabetLength = BinaryPrimitives.ReadUInt16LittleEndian(data[2..]);
        var nodeCount = BinaryPrimitives.ReadInt32LittleEndian(data[4..]);
        if (nodeCount is < 1 or > MaxNodeCount)
            return;

        var firstChildrenOffset = (HeaderLength + (3 * alphabetLength) + 3) & ~3;
        var valueOffsetsOffset = (firstChildrenOffset + (2 * (nodeCount + 1)) + 3) & ~3;
        var end = valueOffsetsOffset + (2 * nodeCount);
        if (data.Length < end)
            return;

        // The header is read with BinaryPrimitives: only the arrays are reversed
        Reverse(data.Slice(HeaderLength, 2 * alphabetLength));
        Reverse(data[firstChildrenOffset..end]);

        static void Reverse(Span<byte> span)
        {
            var values = unsafe(MemoryMarshal.Cast<byte, ushort>(span));
            BinaryPrimitives.ReverseEndianness(values, values);
        }
    }

    private static InvalidDataException CreateInvalidDataException() => new("The hyphenation dictionary is invalid");

    /// <summary>The dictionaries, loaded on first use (in a nested class: the tables of the generated part are initialized first).</summary>
    private static class Registry
    {
        public static readonly IReadOnlyList<string> Languages = Array.AsReadOnly(DictionaryNames);

        public static readonly FrozenDictionary<string, int> Indexes = DictionaryNames.Index().ToFrozenDictionary(entry => entry.Item, entry => entry.Index, StringComparer.OrdinalIgnoreCase);

        public static readonly Lazy<HyphenationDictionary>[] Dictionaries = [.. DictionaryNames.Select((name, index) => new Lazy<HyphenationDictionary>(() => Load(name, DictionaryResources[index], DictionaryVariants[index]), LazyThreadSafetyMode.ExecutionAndPublication))];
    }
}
