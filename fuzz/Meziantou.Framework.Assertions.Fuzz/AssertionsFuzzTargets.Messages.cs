using System.Globalization;
using Meziantou.Framework.Fuzzing;

namespace Meziantou.Framework.Assertions.Fuzz;

/// <summary>
/// <c>assertions-text-messages</c>: the failure message of <c>Equal</c>, <c>StartsWith</c> and <c>EndsWith</c> on two texts
/// gives the index of the first difference. The texts are equal before it, they differ from it, and it is never in the
/// middle of a surrogate pair. <c>assertions-value-messages</c>: the message of a failure on nested collections, some of
/// them shared, has a bounded size.
/// </summary>
public static partial class AssertionsFuzzTargets
{
    private const string DifferenceIndexLabel = "\nIndex of first difference: ";
    private const int MaxMessageStringLength = 40;
    private const int MaxMessageValueLength = 500;

    // The labels, the expressions and the reason, then the values: the two compared values and the two nested ones. A
    // character is escaped as 10 ones (\U000E007F), and an underlined one takes twice its length.
    private const int MaxMessageLength = 4000 + (4 * 20 * MaxMessageStringLength) + (4 * 2 * MaxMessageValueLength);

    private static readonly string[] TextMessageTokens = ["\0", "\U00010400", "\U00010428", "\U0001F600", "\U0001F601", "\U000E007F", "\r\n", "\n", "\u0301", "\u200B", "\"", "\\", "\u0130", "\u0131", "\u212A"];

    private static FormatterOptions MessageOptions { get; } = new() { MaxFormattedStringLength = MaxMessageStringLength, MaxFormattedValueLength = MaxMessageValueLength };

    [FuzzTarget("assertions-text-messages", MaxLength = 4096)]
    [FuzzSeedSource(nameof(GetTextMessageSeeds))]
    [FuzzDictionary(nameof(TextMessageTokens))]
    internal static void TextMessages(byte flags, string texts)
    {
        var separator = texts.IndexOf('\0', StringComparison.Ordinal);
        var expected = separator < 0 ? texts : texts[..separator];
        var actual = separator < 0 ? "" : texts[(separator + 1)..];
        var ignoreCase = (flags & 1) is not 0;
        var comparison = ignoreCase ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;

        using var scope = Assert.UseFormatterOptions(MessageOptions);
        CheckText("Equal", string.Equals(expected, actual, comparison), actual, () => Assert.Equal(expected, actual, ignoreCase));
        CheckText("StartsWith", actual.StartsWith(expected, comparison), actual, () => Assert.StartsWith(expected, actual, ignoreCase));

        // The index is relative to the suffix
        CheckText("EndsWith", actual.EndsWith(expected, comparison), expected.Length <= actual.Length ? actual[^expected.Length..] : null, () => Assert.EndsWith(expected, actual, ignoreCase));

        void CheckText(string assertion, bool expectedResult, string? compared, Action action)
        {
            var message = GetFailureMessage(action);
            var description = $"{assertion} of {FuzzAssert.Format(expected)} and {FuzzAssert.Format(actual)} (ignoreCase: {ignoreCase})";
            FuzzAssert.Equal(expectedResult, message is null, description);
            if (message is null)
                return;

            FuzzAssert.True(message.Length <= MaxMessageLength, $"The message of {description} has {message.Length} characters");

            var labelIndex = message.IndexOf(DifferenceIndexLabel, StringComparison.Ordinal);
            FuzzAssert.True(labelIndex >= 0, $"The message of {description} has no index: {message}");
            var line = message.AsSpan(labelIndex + DifferenceIndexLabel.Length);
            var index = int.Parse(line[..line.IndexOf('\n')].TrimEnd('\r'), CultureInfo.InvariantCulture);
            if (compared is null)
            {
                // The actual text is shorter than the suffix
                FuzzAssert.Equal(0, index, $"Index of {description}");
                return;
            }

            FuzzAssert.True(index <= Math.Min(expected.Length, compared.Length), $"The index {index} of {description} is out of bounds");
            FuzzAssert.False(IsInsideSurrogatePair(expected, index) || IsInsideSurrogatePair(compared, index), $"The index {index} of {description} is in the middle of a surrogate pair");
            FuzzAssert.True(expected.AsSpan(0, index).Equals(compared.AsSpan(0, index), comparison), $"The texts of {description} differ before the index {index}");

            var end = Math.Max(GetCharacterEnd(expected, index), GetCharacterEnd(compared, index));
            var expectedCharacter = expected.AsSpan(index, Math.Min(end, expected.Length) - index);
            var actualCharacter = compared.AsSpan(index, Math.Min(end, compared.Length) - index);
            FuzzAssert.False(expectedCharacter.Equals(actualCharacter, comparison), $"The texts of {description} do not differ at the index {index}");
        }

        static bool IsInsideSurrogatePair(string text, int index) => index > 0 && index < text.Length && char.IsSurrogatePair(text[index - 1], text[index]);
        static int GetCharacterEnd(string text, int index) => index + 1 < text.Length && char.IsSurrogatePair(text[index], text[index + 1]) ? index + 2 : index + 1;
    }

    /// <summary>
    /// The input starts with the number of levels, the number of items of each level and the text of the only difference.
    /// Each level holds the previous one several times, so the text of the whole value would be exponential in the depth.
    /// The next bytes are the kinds of the levels.
    /// </summary>
    [FuzzTarget("assertions-value-messages", MaxLength = 256)]
    [FuzzSeedSource(nameof(GetValueMessageSeeds))]
    internal static void ValueMessages(byte depth, byte width, byte difference, ReadOnlySpan<byte> kinds)
    {
        depth %= 30;
        width = (byte)(1 + (width % 12));

        object expected = "a";
        object actual = "a" + new string('b', difference);
        for (var i = 0; i < depth; i++)
        {
            var kind = FuzzReader.ReadByte(ref kinds);
            expected = CreateLevel(expected, kind, width);
            actual = CreateLevel(actual, kind, width);
        }

        using var scope = Assert.UseFormatterOptions(MessageOptions);
        var description = $"{depth} levels of {width} items";
        CheckMessage("Equal", () => Assert.Equal(expected, actual), fails: difference > 0);
        CheckMessage("Equivalent", () => Assert.Equivalent(expected, actual), fails: difference > 0);
        CheckMessage("EqualUnordered", () => Assert.EqualUnordered(new[] { expected }, new[] { actual }), fails: difference > 0);
        CheckMessage("NotEqual", () => Assert.NotEqual(expected, actual), fails: difference is 0);
        CheckMessage("DoesNotContain", () => Assert.DoesNotContain(expected, new[] { expected, actual }), fails: true);

        void CheckMessage(string assertion, Action action, bool fails)
        {
            var message = GetFailureMessage(action);
            FuzzAssert.Equal(fails, message is not null, $"{assertion} of {description}");
            FuzzAssert.True(message is null || message.Length <= MaxMessageLength, $"The message of {assertion} of {description} has {message?.Length} characters");
        }
    }

    private static object CreateLevel(object value, byte kind, int width)
    {
        return (kind % 6) switch
        {
            0 => Enumerable.Repeat(value, width).ToArray(),
            1 => Enumerable.Repeat(value, width).ToList(),
            2 => Enumerable.Range(0, width).ToDictionary(i => i, _ => value),
            3 => KeyValuePair.Create(width, value),
            4 => (width, value),
            _ => Enumerable.Range(0, width).GroupBy(_ => value).Single(),
        };
    }

    private static string? GetFailureMessage(Action assertion)
    {
        try
        {
            assertion();
            return null;
        }
        catch (AssertionException ex)
        {
            return ex.Message;
        }
    }

    /// <summary>The texts of the unit tests (AssertEqualTests, AssertEndsWithTests, AssertionFormatterTests).</summary>
    private static IEnumerable<(string Name, byte[] Data)> GetTextMessageSeeds()
    {
        (string Name, string Expected, string Actual)[] texts =
        [
            ("equal", "abc", "abc"),
            ("differs", "abc", "abd"),
            ("shorter", "abcd", "abc"),
            ("empty", "", "a"),
            ("case", "Hello", "hello"),
            ("pair-case", "\U00010400x", "\U00010428y"),
            ("low-surrogate", "a\U0001F600", "a\U0001F601"),
            ("high-surrogate-only", "a\U0001F600", "a\uD83D"),
            ("lone-surrogates", "a\uD83Dx", "a\uDE00x"),
            ("line-breaks", "a\r\nb", "a\nb"),
            ("invisible", "a\u200Bb", "ab"),
            ("escaped-plane", new string('a', 60) + "\U000E007F", new string('a', 60) + "\U000E0020"),
            ("window", new string('a', 500) + "b" + new string('c', 500), new string('a', 500) + "d" + new string('c', 500)),
        ];

        foreach (var (name, expected, actual) in texts)
        {
            yield return FuzzSeed.FromText($"text-{name}", [0], expected + "\0" + actual);
            yield return FuzzSeed.FromText($"text-{name}-ignore-case", [1], expected + "\0" + actual);
        }
    }

    private static IEnumerable<(string Name, byte[] Data)> GetValueMessageSeeds()
    {
        yield return ("value-equal", [2, 2, 0, 0, 1]);
        yield return ("value-text", [0, 0, 200]);
        yield return ("value-wide", [1, 11, 3, 0]);
        for (byte kind = 0; kind < 6; kind++)
        {
            yield return ($"value-nested-{kind}", [29, 9, 5, .. Enumerable.Repeat(kind, 29)]);
        }

        yield return ("value-mixed", [29, 3, 5, .. Enumerable.Range(0, 29).Select(i => (byte)i)]);
    }
}
