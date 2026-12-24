using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using Meziantou.Framework.Fuzzing;

namespace Meziantou.Framework.AnsiFormatting.Fuzz;

/// <summary>
/// <see cref="AnsiTextProcessor.RemoveAnsiSequences(string)"/> and its span overload agree, only remove characters, and
/// return the input instance when they remove nothing. They remove something exactly when
/// <see cref="AnsiTextProcessor.ContainsAnsiSequences(string)"/> (string and span) is <see langword="true"/>, and it is
/// <see langword="false"/> for their result. A text without OSC sequence keeps its line feeds, and a terminal shows the
/// same text for the result: the removal does not make a terminal run a sequence that the input does not contain.
/// <see cref="AnsiTextProcessor.ParseTextWithAnsiStyles"/> only removes characters, agrees with
/// <c>RemoveAnsiSequences</c> on the text, and its runs cover the text without gaps, each run not empty
/// and with a style other than the style of the previous run. A complete sequence is read whatever the text before it.
/// </summary>
public static partial class AnsiFormattingFuzzTargets
{
    private const char EscapeCharacter = '\u001b';

    private static readonly string[] Tokens =
    [
        "\u001b", "\u001b[", "\u001b]", "\u0007", "\u001b\\", "[", "]", ";", ":", "m", "K", "H", "A", "?", "?25l", "?25h", " ",
        "0", "1", "3", "4", "7", "22", "23", "24", "27", "31", "39", "42", "49", "97", "107", "38", "48", "5", "2", "255", "256",
        "38;5;", "48;5;", "38;2;", "48;2;", "38:5:", "38:2:", "38:2::", "4:3", "4:0", "99999999999", "2147483647", "2147483648", "\u0000", "\u001b[0m", "\u001b[m", "8;;", "\n", "\u0018", "\u007f", "\\", "\u001b]8;;", "0;title",
    ];

    // Lines written by command-line tools: a logger, OSC 8 hyperlinks, syntax-highlighted code
    private static readonly string[] RealWorldTexts =
    [
        "\u001b[40m\u001b[32minfo\u001b[39m\u001b[22m\u001b[49m: Microsoft.Hosting.Lifetime[14]\u001b[0m Now listening on: \u001b[1mhttp://localhost:5000\u001b[22m \u001b[90m(12 ms)\u001b[0m \u001b[1;31mfailed\u001b[0m",
        "\u001b[32m✔\u001b[0m Build succeeded\u001b[K See \u001b]8;;https://example.com/build/42/report.html\u001b\\the report\u001b]8;;\u001b\\ and \u001b]8;;https://example.com/build/42/logs\u0007the logs\u001b]8;;\u0007",
        "\u001b[38;2;249;38;114mpublic\u001b[0m\u001b[38;2;248;248;242m \u001b[0m\u001b[38;2;102;217;239mstatic\u001b[0m\u001b[3;38;2;253;151;31mvalue\u001b[0m",
    ];

    [FuzzTarget("ansi-remove")]
    [FuzzSeedSource(nameof(GetSeeds))]
    [FuzzDictionary(nameof(Tokens))]
    internal static void Remove(string text)
    {
        var result = AnsiTextProcessor.RemoveAnsiSequences(text);
        FuzzAssert.Equal(result, AnsiTextProcessor.RemoveAnsiSequences(text.AsSpan()), "The string and span overloads of RemoveAnsiSequences disagree");
        CheckSubsequence(result, text, "RemoveAnsiSequences");

        var contains = AnsiTextProcessor.ContainsAnsiSequences(text);
        FuzzAssert.Equal(contains, AnsiTextProcessor.ContainsAnsiSequences(text.AsSpan()), "The string and span overloads of ContainsAnsiSequences disagree");
        if (result.Length != text.Length)
        {
            FuzzAssert.True(contains, "RemoveAnsiSequences removed a sequence ContainsAnsiSequences did not find");
        }
        else
        {
            FuzzAssert.True(ReferenceEquals(result, text), "RemoveAnsiSequences does not return the input when it removes nothing");
            FuzzAssert.False(contains, "ContainsAnsiSequences found a sequence RemoveAnsiSequences did not remove");
        }

        FuzzAssert.False(AnsiTextProcessor.ContainsAnsiSequences(result), "The result of RemoveAnsiSequences contains a sequence");

        // Only OSC sequences can contain a line feed
        if (!text.Contains("\u001b]", StringComparison.Ordinal))
        {
            FuzzAssert.Equal(text.AsSpan().Count('\n'), result.AsSpan().Count('\n'), "RemoveAnsiSequences removed a line feed");
            FuzzAssert.Equal(GetTerminalText(text), GetTerminalText(result), "A terminal does not show the same text without the sequences");
        }
    }

    // The text a terminal shows, with the control characters it executes, for a terminal that only knows the CSI sequences:
    // it executes the control characters inside a sequence, ignores NUL and DEL there, and ESC, CAN and SUB cancel a sequence.
    private static string GetTerminalText(string text)
    {
        var result = new StringBuilder(text.Length);
        var state = TerminalState.Text;
        foreach (var c in text)
        {
            if (c is EscapeCharacter)
            {
                state = TerminalState.Escape;
            }
            else if (state is TerminalState.Text || c is '\u0018' or '\u001a')
            {
                result.Append(c);
                state = TerminalState.Text;
            }
            else if (c is '\0' or '\u007f')
            {
                // Ignored
            }
            else if (c < ' ')
            {
                result.Append(c);
            }
            else if (state is TerminalState.Escape && c is '[')
            {
                state = TerminalState.Csi;
            }
            else if (state is TerminalState.Escape || c > '~')
            {
                result.Append(c);
                state = TerminalState.Text;
            }
            else if (c >= '@')
            {
                state = TerminalState.Text;
            }
        }

        return result.ToString();
    }

    private enum TerminalState
    {
        Text,
        Escape,
        Csi,
    }

    [FuzzTarget("ansi-parse")]
    [FuzzSeedSource(nameof(GetSeeds))]
    [FuzzDictionary(nameof(Tokens))]
    internal static void Parse(string text)
    {
        var parsed = AnsiTextProcessor.ParseTextWithAnsiStyles(text);
        CheckSubsequence(parsed.Text, text, "ParseTextWithAnsiStyles");

        FuzzAssert.Equal(AnsiTextProcessor.RemoveAnsiSequences(text), parsed.Text, "ParseTextWithAnsiStyles and RemoveAnsiSequences disagree on the text");

        if (!text.Contains(EscapeCharacter, StringComparison.Ordinal))
        {
            FuzzAssert.Equal(text, parsed.Text, "A text without escape character is not kept as-is");
        }

        var expectedStart = 0;
        AnsiTextProcessor.AnsiStyle? previousStyle = null;
        foreach (var run in parsed.Runs)
        {
            FuzzAssert.Equal(expectedStart, run.Start, "The runs do not cover the text without gaps");
            FuzzAssert.True(run.End > run.Start, string.Create(CultureInfo.InvariantCulture, $"The run {run.Start}-{run.End} is empty"));
            FuzzAssert.True(previousStyle is null || previousStyle != run.Style, string.Create(CultureInfo.InvariantCulture, $"The run {run.Start}-{run.End} has the style of the previous run"));
            if (run.Style == AnsiTextProcessor.AnsiStyle.None)
            {
                FuzzAssert.True(ReferenceEquals(run.Style, AnsiTextProcessor.AnsiStyle.None), "A run without style does not use AnsiStyle.None");
            }

            expectedStart = run.End;
            previousStyle = run.Style;
        }

        FuzzAssert.Equal(parsed.Text.Length, expectedStart, "The runs do not cover the whole text");

        // Whatever the text before it, even an incomplete sequence, a sequence is read
        CheckAppendedSequence(text, "\u001b[0m", style => ReferenceEquals(style, AnsiTextProcessor.AnsiStyle.None));
        CheckAppendedSequence(text, "\u001b[4:0m", style => !style.Underline);
        CheckAppendedSequence(text, "\u001b[4:3m", style => style.Underline);
    }

    private static void CheckAppendedSequence(string text, string sequence, Func<AnsiTextProcessor.AnsiStyle, bool> isExpectedStyle)
    {
        var parsed = AnsiTextProcessor.ParseTextWithAnsiStyles(text + sequence + "x");
        FuzzAssert.True(parsed.Text is [.., 'x'], "The text after a sequence is not kept");
        FuzzAssert.True(isExpectedStyle(parsed.Runs[^1].Style), $"The sequence {FuzzAssert.Format(sequence)} after the text is not applied");
    }

    // The processed text is the input with some characters removed.
    private static void CheckSubsequence(string result, string input, string method)
    {
        var index = 0;
        foreach (var c in result)
        {
            index = input.IndexOf(c, index, StringComparison.Ordinal);
            FuzzAssert.True(index >= 0, $"{method} returned characters that are not in the input, in this order: {FuzzAssert.Format(result)}");
            index++;
        }
    }

    private static IEnumerable<(string Name, byte[] Data)> GetSeeds()
    {
        var source = FuzzResources.ReadText(typeof(AnsiFormattingFuzzTargets).Assembly, "AnsiTextProcessorTests.cs");
        var texts = StringLiteralRegex().Matches(source)
            .Select(match => Regex.Unescape(match.Groups["value"].Value))
            .Where(text => text.Contains(EscapeCharacter, StringComparison.Ordinal))
            .Concat(RealWorldTexts)
            .Append("Hello World")
            .Distinct(StringComparer.Ordinal);

        var index = 0;
        foreach (var text in texts)
        {
            yield return FuzzSeed.FromText(index.ToString(CultureInfo.InvariantCulture), text);
            index++;
        }
    }

    [GeneratedRegex("""(?<!@)"(?<value>(?:[^"\\\r\n]|\\.)*)"(?!")""", RegexOptions.ExplicitCapture, matchTimeoutMilliseconds: 10_000)]
    private static partial Regex StringLiteralRegex();
}
