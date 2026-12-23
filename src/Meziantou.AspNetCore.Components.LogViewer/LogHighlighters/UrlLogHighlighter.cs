using System.Text.RegularExpressions;

namespace Meziantou.AspNetCore.Components;

/// <summary>A log highlighter that detects and highlights URLs in log messages, making them clickable links.</summary>
public partial class UrlLogHighlighter : ILogHighlighter
{
    /// <summary>Processes the specified text and identifies URLs to be highlighted.</summary>
    /// <param name="text">The text to process.</param>
    /// <returns>A collection of <see cref="LogHighlighterResult"/> objects for each URL found.</returns>
    public IEnumerable<LogHighlighterResult> Process(string text)
    {
        var matches = UrlRegex().Matches(text);
        foreach (Match match in matches)
        {
            if (!TryGetHttpUrl(match.Value, out var url))
                continue;

            yield return new LogHighlighterResult(match.Index, url.Length, Priority: 0) { Link = url };
        }
    }

    private static bool TryGetHttpUrl(string value, out string url)
    {
        url = value[..GetLengthWithoutTrailingPunctuation(value)];
        return Uri.TryCreate(url, UriKind.Absolute, out var uri) && IsHttpScheme(uri.Scheme);
    }

    private static bool IsHttpScheme(string scheme)
    {
        return scheme == Uri.UriSchemeHttp || scheme == Uri.UriSchemeHttps;
    }

    // The punctuation at the end of a URL belongs to the sentence that contains it, even if it is valid in a URL. A closing
    // bracket is part of the URL when the URL contains the opening one, such as https://en.wikipedia.org/wiki/A_(b).
    // The rules are similar to the ones of GitHub: https://github.github.com/gfm/#extended-autolink-path-validation
    private static int GetLengthWithoutTrailingPunctuation(ReadOnlySpan<char> url)
    {
        // The brackets are counted once, so the duration does not depend on the number of characters to remove
        var unmatchedParentheses = url.Count(')') - url.Count('(');
        var unmatchedSquareBrackets = url.Count(']') - url.Count('[');
        var unmatchedCurlyBrackets = url.Count('}') - url.Count('{');

        var length = url.Length;
        while (length > 0)
        {
            switch (url[length - 1])
            {
                case '.' or ',' or ';' or ':' or '!' or '?':
                    break;

                case ')' when unmatchedParentheses > 0:
                    unmatchedParentheses--;
                    break;

                case ']' when unmatchedSquareBrackets > 0:
                    unmatchedSquareBrackets--;
                    break;

                case '}' when unmatchedCurlyBrackets > 0:
                    unmatchedCurlyBrackets--;
                    break;

                default:
                    return length;
            }

            length--;
        }

        return length;
    }

    // The regex matches in linear time. NonBacktracking would keep about 1 KB in memory for each character of the longest URL.
    [GeneratedRegex(@"https?://[^\s""'<>]+", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, matchTimeoutMilliseconds: 5000)]
    private static partial Regex UrlRegex();
}
