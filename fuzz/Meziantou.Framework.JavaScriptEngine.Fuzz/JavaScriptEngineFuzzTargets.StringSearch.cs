using Meziantou.Framework.Fuzzing;

namespace Meziantou.Framework.JavaScriptEngine.Fuzz;

/// <summary>
/// The searches of a string (<see cref="StringSearch"/>): the search of the built-ins, and the Two-Way algorithm that it
/// uses for the long periodic strings, find the occurrences that the searches of .NET find.
/// </summary>
public static partial class JavaScriptEngineFuzzTargets
{
    // The number of copies of the text and of the searched string: the long strings and the periodic ones
    private static readonly int[] StringSearchRepeatCounts = [1, 2, 3, 7, 40, 300];

    private static string[] StringSearchTokens => ["a", "b", "ab", "aab", "abab", "abaab", "\0", "\uFFFF", "\uD83D"];

    // The first bytes choose the number of copies of the text and of the start of the searched string, then the text, the
    // part of the searched string that is repeated, and its end
    [FuzzTarget("javascript-string-search", MaxLength = 1024)]
    [FuzzSeedSource(nameof(GetStringSearchSeeds))]
    [FuzzDictionary(nameof(StringSearchTokens))]
    internal static void StringSearches(ReadOnlySpan<byte> data)
    {
        var textCount = FuzzReader.Pick(StringSearchRepeatCounts, FuzzReader.ReadByte(ref data));
        var valueCount = FuzzReader.Pick(StringSearchRepeatCounts, FuzzReader.ReadByte(ref data));
        var textPart = FuzzText.Decode(FuzzReader.ReadUntil(ref data, Separator));
        var textEnd = FuzzText.Decode(FuzzReader.ReadUntil(ref data, Separator));
        var valuePart = FuzzText.Decode(FuzzReader.ReadUntil(ref data, Separator));
        var valueEnd = FuzzText.Decode(data);
        var text = string.Concat(Enumerable.Repeat(textPart, textCount)) + textEnd;
        text += text;
        var value = string.Concat(Enumerable.Repeat(valuePart, valueCount)) + valueEnd;
        if (value.Length == 0)
            return;

        var first = text.AsSpan().IndexOf(value);
        var last = text.AsSpan().LastIndexOf(value);
        FuzzAssert.Equal(first, StringSearch.TwoWay(text, value, last: false), "Two-Way does not find the first occurrence");
        FuzzAssert.Equal(last, StringSearch.TwoWay(text, value, last: true), "Two-Way does not find the last occurrence");
        FuzzAssert.Equal(first, StringSearch.IndexOf(text, value, 0), "IndexOf does not find the first occurrence");
        FuzzAssert.Equal(last, StringSearch.LastIndexOf(text, 0, text.Length, value), "LastIndexOf does not find the last occurrence");
        if (first >= 0)
        {
            var next = text.AsSpan(first + 1).IndexOf(value);
            FuzzAssert.Equal(next < 0 ? -1 : next + first + 1, StringSearch.IndexOf(text, value, first + 1), "IndexOf does not find the next occurrence");
            FuzzAssert.Equal(text.AsSpan(0, last + value.Length - 1).LastIndexOf(value), StringSearch.LastIndexOf(text, 0, last + value.Length - 1, value), "LastIndexOf does not find the previous occurrence");
        }
    }

    private static IEnumerable<(string Name, byte[] Data)> GetStringSearchSeeds()
    {
        (string TextPart, string TextEnd, string ValuePart, string ValueEnd)[] values =
        [
            ("ab", "", "ab", ""), ("ab", "bb", "ab", "bb"), ("ab", "c", "ba", "b"), ("a", "b", "a", "b"), ("a", "", "a", "b"), ("aab", "aabb", "aab", "aabb"),
            ("abaab", "", "aba", "ab"), ("abcabd", "x", "abc", "abd"), ("", "abc", "", "bc"), ("\uD83D\uDE00", "", "\uDE00\uD83D", ""), ("zaaaa", "aaaaz", "a", "z"),
        ];
        for (var i = 0; i < values.Length; i++)
        {
            for (var count = 0; count < StringSearchRepeatCounts.Length; count++)
            {
                var (textPart, textEnd, valuePart, valueEnd) = values[i];
                yield return ($"{i}-{count}", [(byte)(StringSearchRepeatCounts.Length - 1), (byte)count, .. FuzzText.Encode(textPart), Separator, .. FuzzText.Encode(textEnd), Separator, .. FuzzText.Encode(valuePart), Separator, .. FuzzText.Encode(valueEnd)]);
            }
        }
    }
}
