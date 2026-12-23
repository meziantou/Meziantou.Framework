using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using Meziantou.Framework;
using Meziantou.Framework.Fuzzing;

namespace Meziantou.AspNetCore.Components.LogViewer.Fuzz;

/// <summary>The highlighters read the messages of the logs, which often come from outside the application.</summary>
public static partial class LogHighlighterFuzzTargets
{
    private const string Scope = "b-scope";

    private static readonly string[] Tokens =
    [
        "http://", "https://", "HTTP://", "a.b", "[::1]", ":80", "/", "?", "#", "&", "=", "%20", ".", ",", ";", ":", "!", "(", ")", "[", "]", "{", "}",
        "'", "\"", "<", ">", " ", "\n", "\u00E9", "\u202E", "\u2028", "\0",
        "\u001b[", "\u001b[0m", "\u001b[1m", "\u001b[3m", "\u001b[4m", "\u001b[7m", "\u001b[27m", "\u001b[31m", "\u001b[41m", "\u001b[97m", "\u001b[38;5;200m", "\u001b[48;2;1;2;3m", "\u001b]8;;", "\u001b\\", "m",
    ];

    /// <summary>
    /// The markup is well formed, its text is the visible text of the message, its links are http(s) URLs, and its styles
    /// always set a color different from the one of the background when the colors are inverted.
    /// </summary>
    [FuzzTarget("aspnetcore-components-logviewer-highlight")]
    [FuzzSeedSource(nameof(GetHighlightSeeds))]
    [FuzzDictionary(nameof(Tokens))]
    internal static void Highlight(byte options, string message)
    {
        var highlighters = new List<ILogHighlighter>();
        if ((options & 1) is 0)
        {
            highlighters.Add(new UrlLogHighlighter());
        }

        if ((options & 2) is 0)
        {
            highlighters.Add(new QuoteLogHighlighter());
        }

        var markup = LogHighlighter.Highlight(message, highlighters, Scope).Value;
        var text = ReadMarkup(markup);
        var visibleText = AnsiTextProcessor.RemoveAnsiSequences(message);
        FuzzAssert.Equal(ReplaceSurrogates(visibleText), ReplaceSurrogates(text), "The text of the markup is not the visible text of the message");
    }

    /// <summary>The links are in the text, and end where a reference that removes one character at a time ends them.</summary>
    [FuzzTarget("aspnetcore-components-logviewer-url")]
    [FuzzSeedSource(nameof(GetUrlSeeds))]
    [FuzzDictionary(nameof(Tokens))]
    internal static void Urls(string text)
    {
        var end = 0;
        foreach (var result in new UrlLogHighlighter().Process(text))
        {
            FuzzAssert.True(result.Index >= end && result.Length > 0 && result.Index + result.Length <= text.Length, "A link is out of the text, or overlaps the previous one");
            end = result.Index + result.Length;

            FuzzAssert.Equal(text.Substring(result.Index, result.Length), result.Link, "The link is not the highlighted text");
            FuzzAssert.True(Uri.TryCreate(result.Link, UriKind.Absolute, out var uri) && uri.Scheme is "http" or "https", "The link is not an http(s) URL");
            FuzzAssert.Equal(GetUrlReference(text, result.Index), result.Link, "The link and the reference end at different positions");
        }
    }

    private static string GetUrlReference(string text, int start)
    {
        var end = start;
        while (end < text.Length && !char.IsWhiteSpace(text[end]) && text[end] is not ('"' or '\'' or '<' or '>'))
        {
            end++;
        }

        var url = text[start..end];
        while (url.Length > 0 && (url[^1] is '.' or ',' or ';' or ':' or '!' or '?' || EndsWithUnmatchedBracket(url, '(', ')') || EndsWithUnmatchedBracket(url, '[', ']') || EndsWithUnmatchedBracket(url, '{', '}')))
        {
            url = url[..^1];
        }

        return url;
    }

    private static bool EndsWithUnmatchedBracket(string url, char open, char close)
        => url[^1] == close && url.Count(c => c == close) > url.Count(c => c == open);

    // The encoder replaces the unpaired surrogates, and the two characters of a pair can be in different elements
    private static string ReplaceSurrogates(string value) => string.Create(value.Length, value, static (span, state) =>
    {
        for (var i = 0; i < span.Length; i++)
        {
            span[i] = char.IsSurrogate(state[i]) ? '\uFFFD' : state[i];
        }
    });

    // Reads the exact markup of the highlighter: another tag, attribute or entity is a failure. Returns its text.
    private static string ReadMarkup(string markup)
    {
        var text = new StringBuilder();
        var openElements = new Stack<string>();
        var index = 0;
        while (index < markup.Length)
        {
            if (markup[index] is not '<')
            {
                var end = markup.IndexOf('<', index, StringComparison.Ordinal);
                end = end < 0 ? markup.Length : end;
                AppendDecoded(text, markup.AsSpan(index, end - index));
                index = end;
                continue;
            }

            var tag = TagRegex().Match(markup, index);
            FuzzAssert.True(tag.Success, $"Unexpected markup at {index}: {markup}");
            index += tag.Length;

            if (tag.Groups["end"].Success)
            {
                FuzzAssert.True(openElements.TryPop(out var name) && name == tag.Groups["end"].Value, $"The end tag at {tag.Index} does not match its start tag: {markup}");
                continue;
            }

            openElements.Push(tag.Groups["href"].Success ? "a" : "span");
            if (tag.Groups["href"].Success)
            {
                var link = new StringBuilder();
                AppendDecoded(link, tag.Groups["href"].ValueSpan);
                FuzzAssert.True(Uri.TryCreate(link.ToString(), UriKind.Absolute, out var uri) && uri.Scheme is "http" or "https", $"The link is not an http(s) URL: {markup}");
            }

            if (tag.Groups["background"].Success)
            {
                // The colors of an inverted text without a color, or with one of them, come from the style sheet
                var color = tag.Groups["color"].Value;
                var background = tag.Groups["background"].Value;
                FuzzAssert.False(background.Contains("currentColor", StringComparison.OrdinalIgnoreCase), $"The background is the color of the text: {markup}");
                FuzzAssert.False(color.StartsWith("var(", StringComparison.Ordinal) && color == background, $"The text cannot be read: {markup}");
            }
        }

        FuzzAssert.Equal(0, openElements.Count, "An element is not closed");
        return text.ToString();
    }

    private static void AppendDecoded(StringBuilder result, ReadOnlySpan<char> value)
    {
        while (true)
        {
            var index = value.IndexOf('&');
            var literal = index < 0 ? value : value[..index];
            FuzzAssert.False(literal.ContainsAny("<>\"'"), "A character is not encoded");
            result.Append(literal);
            if (index < 0)
                return;

            var length = value[index..].IndexOf(';');
            FuzzAssert.True(length > 0, "An entity is not closed");
            var entity = value.Slice(index + 1, length - 1);
            if (entity.StartsWith("#x"))
            {
                result.Append(new Rune(int.Parse(entity[2..], NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture)));
            }
            else
            {
                result.Append(entity switch
                {
                    "amp" => '&',
                    "lt" => '<',
                    "gt" => '>',
                    "quot" => '"',
                    _ => throw new FuzzAssertionException($"Unexpected entity: {entity}"),
                });
            }

            value = value[(index + length + 1)..];
        }
    }

    [GeneratedRegex("""
        \G(?:
            </(?<end>a|span)>
            |<a\ b-scope\ class='log-message-match-link'\ target='_blank'\ rel='noopener\ noreferrer'\ href='(?<href>[^']*)'>
            |<span\ b-scope\ class='log-message-match'>
            |<span\ b-scope\ class='log-ansi(?:\ log-ansi-bold)?(?:\ log-ansi-italic)?(?:\ log-ansi-underline)?'
                (?:\ style='(?:color:\ (?<color>rgb\(\d{1,3},\ \d{1,3},\ \d{1,3}\)|var\(--color-background\));)?(?:background-color:\ (?<background>rgb\(\d{1,3},\ \d{1,3},\ \d{1,3}\)|var\(--color-log-foreground\));)?')?>
        )
        """, RegexOptions.ExplicitCapture | RegexOptions.IgnorePatternWhitespace | RegexOptions.CultureInvariant, matchTimeoutMilliseconds: 10_000)]
    private static partial Regex TagRegex();

    private static IEnumerable<(string Name, byte[] Data)> GetHighlightSeeds()
    {
        foreach (var (name, message) in GetMessages())
        {
            yield return FuzzSeed.FromText(name, [0], message);
        }
    }

    private static IEnumerable<(string Name, byte[] Data)> GetUrlSeeds()
    {
        foreach (var (name, message) in GetMessages())
        {
            yield return FuzzSeed.FromText(name, message);
        }
    }

    private static IEnumerable<(string Name, string Message)> GetMessages()
    {
        var index = 0;
        var source = FuzzResources.ReadText(typeof(LogHighlighterFuzzTargets).Assembly, "LogHighlighterTests.cs");
        foreach (var value in StringRegex().Matches(source).Select(match => Regex.Unescape(match.Groups["value"].Value)).Distinct(StringComparer.Ordinal))
        {
            yield return (string.Create(CultureInfo.InvariantCulture, $"test-{index}"), value);
            index++;
        }

        yield return ("empty", "");
        yield return ("brackets", "http://" + new string(')', 100));
        yield return ("surrogates", "\"\uD83D\u001b[31m\uDE00\" \uD83D\uDE00 \uD83D");
        yield return ("markup", "<script>alert('a' & \"b\")</script>");
    }

    [GeneratedRegex("""(?<![@"])"(?<value>(?:[^"\\\r\n]|\\.)*)"(?!")""", RegexOptions.ExplicitCapture, matchTimeoutMilliseconds: 10_000)]
    private static partial Regex StringRegex();
}
