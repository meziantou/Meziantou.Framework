using System.Buffers;
using System.Collections;
using System.Collections.Immutable;
using System.Globalization;
using System.Reflection;
using System.Text;
using Meziantou.Framework.Fuzzing;
using Meziantou.Framework.HumanReadable;

namespace Meziantou.Framework.HumanReadableSerializerFuzz;

/// <summary>
/// Serializes a text as a value, a property name and an array item. Without <see cref="HumanReadableSerializerOptions.ShowInvisibleCharactersInValues"/>,
/// a string is written as is, with its line breaks normalized. With it, no invisible character is left in the output.
/// </summary>
public static class HumanReadableSerializerFuzzTargets
{
    private const char ZeroWidthJoiner = '\u200D';

    private static readonly HumanReadableSerializerOptions DefaultOptions = CreateOptions(showInvisibleCharacters: false);
    private static readonly HumanReadableSerializerOptions ShowInvisibleCharactersOptions = CreateOptions(showInvisibleCharacters: true);

    private static readonly string[] Tokens =
    [
        " ", "  ", "\t", "\r", "\n", "\r\n", "\f", "\0", "\u007F", "\u0085", "\u00A0", "\u00AD", "\u2028", "\u2029", "\u200B", "\u200C", "\u200D", "\u2060", "\uFEFF", "\u202E", "\u3000",
        "\uD83D\uDC68", "\uD83D\uDC69", "\u2764\uFE0F", "\uD83C\uDFFD", "\u0915\u094D", "a", "-", ":", "~",
        "\uFE0F", "\uFE0E", "\u20E3", "\u3164", "\u115F", "\u034F", "\u180B", "\u2800", "\uD800", "\uDC00", "\uDB40\uDC61", "\uDB40\uDC7F", "\uDB40\uDD00", "\uD83C\uDFF4\uDB40\uDC67\uDB40\uDC62\uDB40\uDC73\uDB40\uDC63\uDB40\uDC74\uDB40\uDC7F",
        "<null>", "[]", "{}", "1", "true", "\"", "\\", "- ", ": ", "<1; 2>",
    ];

    // The texts of the unit tests about invisible characters and line breaks
    private static readonly string[] Examples =
    [
        "", "a", "John Doe", "a b\tc\r\nd\ne\0", "line 1\r\nline\t2", "a\r\n\rb\n", "a\nb", "a b\nc", "a\tb\0c d\u007F", "  a  b  \n c \t\n   ",
        "a\u00A0b\u2009c\u3000d\u200Be\u2060f\uFEFFg\u1680h", "\u00A0 a \u00A0", "a\u2028b\u0085c", "a b ", " c d", "a\u00ADb\u202Ec",
        "\uD83D\uDC68\u200D\uD83D\uDC69\u200D\uD83D\uDC67", "\u2764\uFE0F\u200D\uD83D\uDD25", "\uD83E\uDDD1\uD83C\uDFFD\u200D\uD83D\uDCBB", "\uD83D\uDC68\u200D\uD83D\uDC69 a\u200Db",
        "a\u200Db", "\uD83D\uDC68\u200Db", "a\u200D\uD83D\uDC69", "\uD83D\uDC68\u200D", "\u200D\uD83D\uDC69", "\u0915\u094D\u200D\u0937", "a\u200Cb", "\uD83D\uDC68\u200C\uD83D\uDC69",
        "  The quick brown fox jumps over the lazy dog\u00ADThe quick brown fox jumps over the lazy dog\t\uD83D\uDC68\u200D\uD83D\uDC69The quick brown fox\u200D~ ",
        "\uD800", "a\uDC00b",
        "a\uDB40\uDC61b", "a\uDB40\uDD00b", "a\u3164b\uFFA0\u115F\u1160\u034F\u180B\u17B4", "a \u2800", "1\uFE0F\u20E3 1\uFE0F", "\u2764\uFE0F\uFE0F", "a\uFE00",
        "\uD83C\uDFF4\uDB40\uDC67\uDB40\uDC62\uDB40\uDC73\uDB40\uDC63\uDB40\uDC74\uDB40\uDC7F!", "\uD83C\uDFF4\uDB40\uDC67\uDB40\uDC62",
        "<null>", "[]", "{}", "1", "-1.5E+20", "true", "B: 1\nC: 2", "- a\n- b", "\"1\"", "C:\\a: \"b\"", "<1; 2.5>",
    ];

    private static readonly HumanReadableSerializerOptions ExceptionOptions = CreateExceptionOptions(showInvisibleCharacters: false);
    private static readonly HumanReadableSerializerOptions ShowInvisibleCharactersExceptionOptions = CreateExceptionOptions(showInvisibleCharacters: true);

    private static HumanReadableSerializerOptions CreateExceptionOptions(bool showInvisibleCharacters)
    {
        var options = new HumanReadableSerializerOptions { ShowInvisibleCharactersInValues = showInvisibleCharacters }.AddExceptionConverter();
        options.MakeReadOnly();
        return options;
    }

    private static HumanReadableSerializerOptions CreateOptions(bool showInvisibleCharacters)
    {
        var options = new HumanReadableSerializerOptions { ShowInvisibleCharactersInValues = showInvisibleCharacters };
        options.MakeReadOnly();
        return options;
    }

    /// <summary>The input is an option byte (bit 0: show the invisible characters) followed by a text.</summary>
    [FuzzTarget("human-readable-serializer-text")]
    [FuzzSeedSource(nameof(GetSeeds))]
    [FuzzDictionary(nameof(Tokens))]
    internal static void SerializeText(byte showInvisibleCharactersByte, string text)
    {
        var showInvisibleCharacters = (showInvisibleCharactersByte & 1) != 0;
        var options = showInvisibleCharacters ? ShowInvisibleCharactersOptions : DefaultOptions;

        var output = HumanReadableSerializer.Serialize(text, options);
        if (showInvisibleCharacters)
        {
            CheckNoInvisibleCharacters(output, isIndented: false);

            // Printable ASCII characters are written as is, except the spaces at the edges of a line
            if (text.AsSpan().IndexOfAnyExceptInRange(' ', '~') < 0)
            {
                var trimmed = text.Trim(' ');
                var leading = text.Length - text.TrimStart(' ').Length;
                var trailing = trimmed.Length == 0 ? 0 : text.Length - text.TrimEnd(' ').Length;
                FuzzAssert.Equal(new string('\u2420', leading) + trimmed + new string('\u2420', trailing), output, "A printable ASCII text is not written as is");
            }
        }
        else
        {
            FuzzAssert.Equal(text.ReplaceLineEndings("\n"), output, "A string is not written as is with its line breaks normalized");
        }

        // The same text in an object and in an array, so it follows a property name or an array item marker, with an indentation
        var obj = new Dictionary<string, object> { [text] = text, ["Items"] = new[] { text, text } };
        var nestedOutput = HumanReadableSerializer.Serialize(new { Value = obj }, options);
        if (showInvisibleCharacters)
        {
            CheckNoInvisibleCharacters(nestedOutput, isIndented: true);
        }

        if (text.Length > 0 && text.AsSpan().IndexOfAny('\r', '\n') < 0 && text.AsSpan().IndexOfAny("\f\u0085\u2028\u2029") < 0 && !showInvisibleCharacters)
        {
            FuzzAssert.True(nestedOutput.Contains("- " + text, StringComparison.Ordinal), "A single-line array item is not written after its marker");
        }
    }

    /// <summary>
    /// The input is an option byte (bit 0: show the invisible characters) followed by a text. The characters of the text are the keys of dictionaries.
    /// A dictionary whose keys are characters is written as the dictionary whose keys are the same strings, as a list of key-value pairs when a key is written on several lines.
    /// A converter that writes the strings as the built-in one does not change the output.
    /// </summary>
    [FuzzTarget("human-readable-serializer-dictionary-keys")]
    [FuzzSeedSource(nameof(GetSeeds))]
    [FuzzDictionary(nameof(Tokens))]
    internal static void SerializeDictionaryKeys(byte showInvisibleCharactersByte, string text)
    {
        var showInvisibleCharacters = (showInvisibleCharactersByte & 1) != 0;
        var options = showInvisibleCharacters ? ShowInvisibleCharactersOptions : DefaultOptions;

        // Sorted, so the Hashtable, whose keys are sorted, is written in the same order
        var keys = text.Distinct().Order().ToArray();
        var charDictionary = new Dictionary<char, int>();
        var stringDictionary = new Dictionary<string, int>(StringComparer.Ordinal);
        var hashtable = new Hashtable();
        var stringHashtable = new Hashtable();
        for (var i = 0; i < keys.Length; i++)
        {
            charDictionary[keys[i]] = i;
            stringDictionary[keys[i].ToString()] = i;
            hashtable[keys[i]] = i;
            stringHashtable[keys[i].ToString()] = i;
        }

        var output = HumanReadableSerializer.Serialize(charDictionary, options);
        FuzzAssert.Equal(output, HumanReadableSerializer.Serialize(hashtable, options), "A Hashtable is not written as the generic dictionary with the same keys");

        var isMultiLine = keys.Any(key => key is '\r' or '\n' or '\f' or '\u0085' or '\u2028' or '\u2029');
        if (isMultiLine)
        {
            FuzzAssert.True(output.StartsWith("- Key:", StringComparison.Ordinal), "A dictionary with a multi-line key is not written as a list of key-value pairs");
        }

        FuzzAssert.Equal(HumanReadableSerializer.Serialize(stringDictionary, options), output, "A dictionary with scalar keys is not written as the dictionary with the same string keys");
        FuzzAssert.Equal(HumanReadableSerializer.Serialize(stringHashtable, options), output, "A Hashtable is not written as the generic dictionary with the same string keys");
        FuzzAssert.Equal(HumanReadableSerializer.Serialize(stringDictionary.ToList(), options), output, "A list of pairs is not written as the dictionary with the same string keys");

        object[] values =
        [
            new Dictionary<string, string>(StringComparer.Ordinal) { [text] = text },
            new System.Collections.Specialized.ListDictionary { [text] = text },
            new System.Collections.Specialized.StringDictionary { [text] = text },
        ];
        var stringConverterOptions = showInvisibleCharacters ? ShowInvisibleCharactersStringConverterOptions : StringConverterOptions;
        foreach (var value in values)
        {
            FuzzAssert.Equal(HumanReadableSerializer.Serialize(value, options), HumanReadableSerializer.Serialize(value, stringConverterOptions), "A converter that writes the strings as is changes the output");
        }
    }

    private static readonly HumanReadableSerializerOptions StringConverterOptions = CreateStringConverterOptions(showInvisibleCharacters: false);
    private static readonly HumanReadableSerializerOptions ShowInvisibleCharactersStringConverterOptions = CreateStringConverterOptions(showInvisibleCharacters: true);

    private static HumanReadableSerializerOptions CreateStringConverterOptions(bool showInvisibleCharacters)
    {
        var options = new HumanReadableSerializerOptions { ShowInvisibleCharactersInValues = showInvisibleCharacters };
        options.Converters.Add(new AsIsStringConverter());
        options.MakeReadOnly();
        return options;
    }

    private sealed class AsIsStringConverter : HumanReadableConverter<string>
    {
        protected override void WriteValue(HumanReadableTextWriter writer, string? value, HumanReadableSerializerOptions options) => writer.WriteValue(value!);
    }

    /// <summary>
    /// The input is an option byte (bit 0: show the invisible characters) followed by a text, used as the message of an exception and the key of its data.
    /// The exception is written as an object with the same members, and so is a <see cref="TargetInvocationException"/> without inner exception.
    /// </summary>
    [FuzzTarget("human-readable-serializer-exception")]
    [FuzzSeedSource(nameof(GetSeeds))]
    [FuzzDictionary(nameof(Tokens))]
    internal static void SerializeException(byte showInvisibleCharactersByte, string text)
    {
        var showInvisibleCharacters = (showInvisibleCharactersByte & 1) != 0;
        var options = showInvisibleCharacters ? ShowInvisibleCharactersExceptionOptions : ExceptionOptions;

        var exception = new InvalidOperationException(text, new ArgumentException(text, text));
        exception.Data[text] = 1;
        var output = HumanReadableSerializer.Serialize(exception, options);

        var innerMessage = new ArgumentException(text, text).Message;
        var expected = HumanReadableSerializer.Serialize(new
        {
            Type = "System.InvalidOperationException",
            Message = text,
            Data = new Dictionary<string, int>(StringComparer.Ordinal) { [text] = 1 },
            InnerException = new { Type = "System.ArgumentException", Message = innerMessage, ParamName = text },
        }, options);
        FuzzAssert.Equal(expected, output, "An exception is not written as an object with the same members");

        // A TargetInvocationException is replaced by its inner exception, when it has one
        FuzzAssert.Equal(expected, HumanReadableSerializer.Serialize(new TargetInvocationException(text, exception), options), "A TargetInvocationException is not written as its inner exception");

        var expectedWithoutInnerException = HumanReadableSerializer.Serialize(new { Type = "System.Reflection.TargetInvocationException", Message = text }, options);
        FuzzAssert.Equal(expectedWithoutInnerException, HumanReadableSerializer.Serialize(new TargetInvocationException(text, inner: null), options), "A TargetInvocationException without inner exception is not written as an object with the same members");
    }

    // The spaces at the edges of a value are replaced. An indented line starts with spaces, but no line ends with one.
    private static void CheckNoInvisibleCharacters(string output, bool isIndented)
    {
        foreach (var line in output.Split('\n'))
        {
            FuzzAssert.False(line.Length > 0 && ((!isIndented && line[0] is ' ') || line[^1] is ' '), "A line starts or ends with a space: " + FuzzAssert.Format(line));
            Rune? previous = null;
            var isInFlag = false;
            for (var i = 0; i < line.Length;)
            {
                FuzzAssert.True(Rune.DecodeFromUtf16(line.AsSpan(i), out var rune, out var charsConsumed) is OperationStatus.Done, "An unpaired surrogate is left in the output");
                i += charsConsumed;

                var isTag = rune.Value is >= 0xE0020 and <= 0xE007F;
                isInFlag = rune.Value is 0x1F3F4 || (isInFlag && isTag);
                var isAllowed = rune.Value is ' ' or ZeroWidthJoiner || (isTag && isInFlag);
                if (rune.Value is 0xFE0E or 0xFE0F)
                {
                    // Only allowed after an emoji: a symbol, a keycap or a punctuation mark
                    isAllowed = previous is { } emoji && !IsInvisible(emoji) && (emoji.Value is 0x2139 || !Rune.IsLetter(emoji)) && (!Rune.IsDigit(emoji) || (i < line.Length && line[i] is '\u20E3'));
                }

                FuzzAssert.False(!isAllowed && IsInvisible(rune), $"An invisible character is left in the output: U+{rune.Value:X4}");
                previous = rune;
            }
        }

        static bool IsInvisible(Rune rune)
        {
            return Rune.IsWhiteSpace(rune)
                || Rune.GetUnicodeCategory(rune) is UnicodeCategory.Control or UnicodeCategory.Format or UnicodeCategory.LineSeparator or UnicodeCategory.ParagraphSeparator
                || rune.Value is 0x034F or 0x115F or 0x1160 or 0x17B4 or 0x17B5 or (>= 0x180B and <= 0x180F) or 0x2800 or 0x3164 or (>= 0xFE00 and <= 0xFE0F) or 0xFFA0 or (>= 0xE0000 and <= 0xE0FFF);
        }
    }

    /// <summary>
    /// The input is a text. With <see cref="HumanReadableSerializerOptions.QuoteAmbiguousStrings"/>, a string is written as is or quoted, and the string that has the text
    /// of another value (an object, a list or a number built from the input) is always quoted.
    /// </summary>
    [FuzzTarget("human-readable-serializer-quote")]
    [FuzzSeedSource(nameof(GetTextSeeds))]
    [FuzzDictionary(nameof(Tokens))]
    internal static void QuoteAmbiguousStrings(string text)
    {
        var normalizedText = text.ReplaceLineEndings("\n");
        var output = HumanReadableSerializer.Serialize(text, QuoteOptions);
        if (output is ['"', ..])
        {
            FuzzAssert.True(output is ['"', .., '"'], "The closing quote is missing");
            FuzzAssert.Equal(normalizedText, Unquote(output[1..^1]), "The quoted string is not the original one");
        }
        else
        {
            FuzzAssert.Equal(normalizedText, output, "A string that is not quoted is not written as is");
        }

        var multiDimensionalArray = Array.CreateInstance(typeof(string), 1, 1);
        multiDimensionalArray.SetValue(text, 0, 0);

        object?[] values =
        [
            null,
            new object(),
            Array.Empty<int>(),
            text.Length,
            text.Length / 7d,
            text.Length % 2 is 0,
            new System.Numerics.Complex(text.Length, 1),
            new[] { text },
            multiDimensionalArray,
            new Dictionary<string, string>(StringComparer.Ordinal) { [text] = text },
            new { Value = text },
        ];
        foreach (var value in values)
        {
            var valueText = HumanReadableSerializer.Serialize(value, QuoteOptions);
            FuzzAssert.True(HumanReadableSerializer.Serialize(valueText, QuoteOptions) is ['"', ..], "A string is written as another value: " + FuzzAssert.Format(valueText));
        }

        static string Unquote(string value)
        {
            var sb = new StringBuilder();
            for (var i = 0; i < value.Length; i++)
            {
                FuzzAssert.False(value[i] is '"', "A quote is not escaped");
                if (value[i] is '\\')
                {
                    i++;
                    FuzzAssert.True(i < value.Length && value[i] is '"' or '\\', "Invalid escape sequence");
                }

                sb.Append(value[i]);
            }

            return sb.ToString();
        }
    }

    /// <summary>
    /// The input is a text whose items are separated by commas. An <see cref="ImmutableHashSet{T}"/> or an <see cref="ImmutableDictionary{TKey, TValue}"/> is written the same way
    /// whatever the hash codes of its items, and has the same lines as a list.
    /// </summary>
    [FuzzTarget("human-readable-serializer-unordered")]
    [FuzzSeedSource(nameof(GetUnorderedSeeds))]
    [FuzzDictionary(nameof(UnorderedTokens))]
    internal static void SerializeUnorderedCollections(string text)
    {
        var items = text.Split(',').Distinct(StringComparer.Ordinal).ToArray();
        var comparers = new[] { new SeededComparer(1), new SeededComparer(-7919) };

        var sets = comparers.Select(comparer => HumanReadableSerializer.Serialize(new { Items = new object[] { ImmutableHashSet.Create(comparer, items), 1 } })).ToArray();
        FuzzAssert.Equal(sets[0], sets[1], "The output of a set depends on the hash codes");
        var list = HumanReadableSerializer.Serialize(new { Items = new object[] { items, 1 } });
        FuzzAssert.Equal(SortLines(list), SortLines(sets[0]), "The items of the set are not written as the items of a list");

        var dictionaries = comparers.Select(comparer => HumanReadableSerializer.Serialize(new { Items = items.ToImmutableDictionary(item => item, item => item.Length, comparer) })).ToArray();
        FuzzAssert.Equal(dictionaries[0], dictionaries[1], "The output of a dictionary depends on the hash codes");
        var sortedDictionary = new SortedDictionary<string, int>(items.ToDictionary(item => item, item => item.Length, StringComparer.Ordinal), StringComparer.Ordinal);
        FuzzAssert.Equal(HumanReadableSerializer.Serialize(new { Items = sortedDictionary }), dictionaries[0], "The keys of the dictionary are not sorted");

        // A line break in the text is a key that cannot be written as the name of a property
        var charDictionaries = comparers.Select(comparer => HumanReadableSerializer.Serialize(new { Items = text.Distinct().ToImmutableDictionary(item => item, item => (int)item, comparer) })).ToArray();
        FuzzAssert.Equal(charDictionaries[0], charDictionaries[1], "The output of a dictionary with scalar keys depends on the hash codes");

        // The marker of the first item is on the line of the parent item
        static string SortLines(string value) => string.Join('\n', value.Split('\n').Select(line => line.TrimStart(' ', '-')).Order(StringComparer.Ordinal));
    }

    /// <summary>
    /// The input is an option byte (the ignore condition) followed by a text whose items are separated by commas; an empty text has no item. A sequence that can be enumerated
    /// only once is written as the list that has the same items, and is ignored when the list is.
    /// </summary>
    [FuzzTarget("human-readable-serializer-one-shot-sequence")]
    [FuzzSeedSource(nameof(GetOneShotSequenceSeeds))]
    [FuzzDictionary(nameof(UnorderedTokens))]
    internal static void SerializeOneShotSequence(byte condition, string text)
    {
        var options = IgnoreConditionOptions[condition % IgnoreConditionOptions.Length];
        var items = text.Length is 0 ? [] : text.Split(',');
        var pairs = items.Select((item, index) => KeyValuePair.Create(item, index)).ToArray();

        var expected = HumanReadableSerializer.Serialize(new { Items = items, Pairs = pairs, Objects = items, End = 1 }, options);
        var output = HumanReadableSerializer.Serialize(new { Items = new OneShotSequence<string>(items), Pairs = new OneShotSequence<KeyValuePair<string, int>>(pairs), Objects = ReadOnce(items), End = 1 }, options);
        FuzzAssert.Equal(expected, output, "A sequence that can be enumerated once is not written as a list");

        static IEnumerable ReadOnce(string[] items) => new OneShotNonGenericSequence(items.GetEnumerator());
    }

    private static readonly HumanReadableSerializerOptions[] IgnoreConditionOptions =
    [
        CreateIgnoreConditionOptions(HumanReadableIgnoreCondition.Never),
        CreateIgnoreConditionOptions(HumanReadableIgnoreCondition.WhenWritingEmptyCollection),
        CreateIgnoreConditionOptions(HumanReadableIgnoreCondition.WhenWritingDefaultOrEmptyCollection),
    ];

    private static HumanReadableSerializerOptions CreateIgnoreConditionOptions(HumanReadableIgnoreCondition condition)
    {
        var options = new HumanReadableSerializerOptions { DefaultIgnoreCondition = condition };
        options.MakeReadOnly();
        return options;
    }

    private sealed class OneShotSequence<T>(IEnumerable<T> items) : IEnumerable<T>
    {
        private IEnumerable<T>? _items = items;

        public IEnumerator<T> GetEnumerator()
        {
            FuzzAssert.True(_items is not null, "The sequence is enumerated twice");
            var result = _items.GetEnumerator();
            _items = null;
            return result;
        }

        IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
    }

    private sealed class OneShotNonGenericSequence(IEnumerator items) : IEnumerable
    {
        private IEnumerator? _items = items;

        public IEnumerator GetEnumerator()
        {
            FuzzAssert.True(_items is not null, "The sequence is enumerated twice");
            var result = _items;
            _items = null;
            return result;
        }
    }

    private static readonly string[] UnorderedTokens = [",", "\n", " ", "- ", "a", "b", "aa"];

    private static readonly HumanReadableSerializerOptions QuoteOptions = CreateQuoteOptions();

    private static HumanReadableSerializerOptions CreateQuoteOptions()
    {
        var options = new HumanReadableSerializerOptions { QuoteAmbiguousStrings = true };
        options.MakeReadOnly();
        return options;
    }

    // The order of the immutable collections depends on the hash codes, which this comparer changes without starting another process
    private sealed class SeededComparer(int seed) : IEqualityComparer<string>, IEqualityComparer<char>
    {
        public bool Equals(char x, char y) => x == y;

        public int GetHashCode(char obj) => unchecked(obj * seed);

        public bool Equals(string? x, string? y) => string.Equals(x, y, StringComparison.Ordinal);

        public int GetHashCode(string obj)
        {
            var hash = seed;
            foreach (var c in obj)
            {
                hash = unchecked((hash * 31) + (c * seed));
            }

            return hash;
        }
    }

    private static IEnumerable<(string Name, byte[] Data)> GetTextSeeds()
    {
        for (var i = 0; i < Examples.Length; i++)
        {
            yield return FuzzSeed.FromText("text-" + i.ToString(CultureInfo.InvariantCulture), [], Examples[i]);
        }
    }

    private static IEnumerable<(string Name, byte[] Data)> GetUnorderedSeeds()
    {
        yield return FuzzSeed.FromText("words", [], "eps,beta,alpha,gamma,delta");
        yield return FuzzSeed.FromText("single", [], "a");
        yield return FuzzSeed.FromText("empty-item", [], "b,,a");
        yield return FuzzSeed.FromText("multi-line-items", [], "c\nd,b\n\na,\n,a");
    }

    private static IEnumerable<(string Name, byte[] Data)> GetOneShotSequenceSeeds()
    {
        for (byte condition = 0; condition < IgnoreConditionOptions.Length; condition++)
        {
            var suffix = "-condition-" + condition.ToString(CultureInfo.InvariantCulture);
            yield return FuzzSeed.FromText("empty" + suffix, [condition], "");
            yield return FuzzSeed.FromText("single" + suffix, [condition], "a");
            yield return FuzzSeed.FromText("several" + suffix, [condition], "b,a,c");
            yield return FuzzSeed.FromText("empty-item" + suffix, [condition], "b,,a");
            yield return FuzzSeed.FromText("multi-line-items" + suffix, [condition], "c\nd,b\n\na,\n,a");
        }
    }

    private static IEnumerable<(string Name, byte[] Data)> GetSeeds()
    {
        for (var i = 0; i < Examples.Length; i++)
        {
            yield return FuzzSeed.FromText("text-" + i.ToString(CultureInfo.InvariantCulture), [0], Examples[i]);
            yield return FuzzSeed.FromText("invisible-" + i.ToString(CultureInfo.InvariantCulture), [1], Examples[i]);
        }
    }
}
