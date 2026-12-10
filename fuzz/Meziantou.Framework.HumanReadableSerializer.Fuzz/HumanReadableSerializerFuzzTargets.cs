using System.Globalization;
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
    ];

    public static IReadOnlyList<FuzzTarget> All { get; } =
    [
        new("human-readable-serializer-text", SerializeText) { Seeds = GetSeeds, Dictionary = Tokens },
        new("human-readable-serializer-dictionary-keys", SerializeDictionaryKeys) { Seeds = GetSeeds, Dictionary = Tokens },
        new("human-readable-serializer-exception", SerializeException) { Seeds = GetSeeds, Dictionary = Tokens },
        .. HumanReadableSerializerGraphFuzzTargets.All,
        .. HumanReadableSerializerDateFuzzTargets.All,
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
    private static void SerializeText(ReadOnlySpan<byte> data)
    {
        var showInvisibleCharacters = (FuzzInput.ReadByte(ref data) & 1) != 0;
        var text = FuzzInput.ReadText(data);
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
    /// A dictionary whose keys are characters is written as the dictionary whose keys are the same strings, unless a key is written on several lines.
    /// </summary>
    private static void SerializeDictionaryKeys(ReadOnlySpan<byte> data)
    {
        var showInvisibleCharacters = (FuzzInput.ReadByte(ref data) & 1) != 0;
        var text = FuzzInput.ReadText(data);
        var options = showInvisibleCharacters ? ShowInvisibleCharactersOptions : DefaultOptions;

        // Sorted, so the Hashtable, whose keys are sorted, is written in the same order
        var keys = text.Distinct().Order().ToArray();
        var charDictionary = new Dictionary<char, int>();
        var stringDictionary = new Dictionary<string, int>(StringComparer.Ordinal);
        var hashtable = new System.Collections.Hashtable();
        for (var i = 0; i < keys.Length; i++)
        {
            charDictionary[keys[i]] = i;
            stringDictionary[keys[i].ToString()] = i;
            hashtable[keys[i]] = i;
        }

        var output = HumanReadableSerializer.Serialize(charDictionary, options);
        FuzzAssert.Equal(output, HumanReadableSerializer.Serialize(hashtable, options), "A Hashtable is not written as the generic dictionary with the same keys");

        var isMultiLine = keys.Any(key => key is '\r' or '\n' or '\f' or '\u0085' or '\u2028' or '\u2029');
        if (isMultiLine)
        {
            FuzzAssert.True(output.StartsWith("- Key:", StringComparison.Ordinal), "A dictionary with a multi-line key is not written as a list of key-value pairs");
        }
        else
        {
            FuzzAssert.Equal(HumanReadableSerializer.Serialize(stringDictionary, options), output, "A dictionary with scalar keys is not written as the dictionary with the same string keys");
        }
    }

    /// <summary>
    /// The input is an option byte (bit 0: show the invisible characters) followed by a text, used as the message of an exception and the key of its data.
    /// The exception is written as an object with the same members.
    /// </summary>
    private static void SerializeException(ReadOnlySpan<byte> data)
    {
        var showInvisibleCharacters = (FuzzInput.ReadByte(ref data) & 1) != 0;
        var text = FuzzInput.ReadText(data);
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
    }

    // The spaces at the edges of a value are replaced. An indented line starts with spaces, but no line ends with one.
    private static void CheckNoInvisibleCharacters(string output, bool isIndented)
    {
        foreach (var line in output.Split('\n'))
        {
            FuzzAssert.False(line.Length > 0 && ((!isIndented && line[0] is ' ') || line[^1] is ' '), "A line starts or ends with a space: " + FuzzAssert.Format(line));
            for (var i = 0; i < line.Length; i++)
            {
                var c = line[i];
                if (c is ' ' or ZeroWidthJoiner)
                    continue;

                var category = char.GetUnicodeCategory(c);
                FuzzAssert.False(char.IsWhiteSpace(c) || category is UnicodeCategory.Control or UnicodeCategory.Format or UnicodeCategory.LineSeparator or UnicodeCategory.ParagraphSeparator,
                    "An invisible character is left in the output: U+" + ((int)c).ToString("X4", CultureInfo.InvariantCulture));
            }
        }
    }

    private static IEnumerable<FuzzSeed> GetSeeds()
    {
        for (var i = 0; i < Examples.Length; i++)
        {
            yield return FuzzSeed.FromText("text-" + i.ToString(CultureInfo.InvariantCulture), [0], Examples[i]);
            yield return FuzzSeed.FromText("invisible-" + i.ToString(CultureInfo.InvariantCulture), [1], Examples[i]);
        }
    }
}
