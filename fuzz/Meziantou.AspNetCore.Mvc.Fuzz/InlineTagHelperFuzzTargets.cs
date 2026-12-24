using System.Text.RegularExpressions;
using Meziantou.AspNetCore.Mvc.TagHelpers;
using Meziantou.Framework.Fuzzing;

namespace Meziantou.AspNetCore.Mvc.Fuzz;

/// <summary>The inlined files are the content of an element: they must not change where the HTML parser ends it.</summary>
public static partial class InlineTagHelperFuzzTargets
{
    private static readonly string[] Tokens = ["<!--", "-->", "--", "->", "<script", "<SCRIPT", "</script", "</Script", "</style", "<\\/script", "\\u003Cscript", "\\", "<", "/", ">", " ", "\t", "\n", "\f", "\r"];

    /// <summary>The element ends at its own end tag, and the escaping only changes what it must.</summary>
    [FuzzTarget("aspnetcore-mvc-inline-script")]
    [FuzzSeedSource(nameof(GetScriptSeeds))]
    [FuzzDictionary(nameof(Tokens))]
    internal static void Script(string content)
    {
        var escaped = InlineTagHelper.EscapeScript(content);

        var end = FindEndOfScript(escaped + "</script><p>");
        FuzzAssert.True(end == escaped.Length, $"The script ends at {end} instead of {escaped.Length}: {escaped}");
        FuzzAssert.True(InlineTagHelper.EscapeScript(escaped) == escaped, $"The escaped content is escaped again: {escaped}");
        FuzzAssert.True(Unescape(escaped) == Unescape(content), $"The content has changed: {escaped}");

        // The beginning of an end tag is always escaped, even when the name is longer or the parser ignores it
        if (!content.Contains("</script", StringComparison.OrdinalIgnoreCase) && FindEndOfScript(content + "</script><p>") == content.Length)
        {
            FuzzAssert.True(escaped == content, $"The content did not need to be escaped: {escaped}");
        }
    }

    /// <summary>The element ends at its own end tag.</summary>
    [FuzzTarget("aspnetcore-mvc-inline-style")]
    [FuzzSeedSource(nameof(GetStyleSeeds))]
    [FuzzDictionary(nameof(Tokens))]
    internal static void Style(string content)
    {
        var escaped = InlineTagHelper.EscapeClosingTag(content, "style");

        FuzzAssert.False(escaped.Contains("</style", StringComparison.OrdinalIgnoreCase), $"The content closes the element: {escaped}");
        FuzzAssert.True(
            escaped.Replace("<\\/", "</", StringComparison.Ordinal) == content.Replace("<\\/", "</", StringComparison.Ordinal),
            $"The content has changed: {escaped}");
    }

    private static string Unescape(string value) => EscapedTagRegex().Replace(value, "<");

    // "\<" and "<" are the same character in a string
    [GeneratedRegex(@"(\\*\\u003C|\\*<)(?=script)|<\\?(?=/script)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.ExplicitCapture, matchTimeoutMilliseconds: -1)]
    private static partial Regex EscapedTagRegex();

    /// <summary>
    /// The states of the HTML tokenizer for the content of a script element (https://html.spec.whatwg.org/multipage/parsing.html#script-data-state).
    /// Returns the position of the end tag of the element, or -1.
    /// </summary>
    private static int FindEndOfScript(string html)
    {
        var escaped = false;
        var doubleEscaped = false;
        var dashCount = 0;
        for (var i = 0; i < html.Length; i++)
        {
            var c = html[i];
            if (escaped && c is '>' && dashCount >= 2)
            {
                escaped = false;
                doubleEscaped = false;
            }

            dashCount = c is '-' ? dashCount + 1 : 0;
            if (c is not '<')
                continue;

            if (!escaped && html.AsSpan(i).StartsWith("<!--", StringComparison.Ordinal))
            {
                escaped = true;
                dashCount = 2;
                i += 3;
            }
            else if (IsTag(html, i + 1, "/script"))
            {
                if (!doubleEscaped)
                    return i;

                doubleEscaped = false;
            }
            else if (escaped && IsTag(html, i + 1, "script"))
            {
                doubleEscaped = true;
            }
        }

        return -1;
    }

    private static bool IsTag(string html, int index, string name)
    {
        return html.AsSpan(index).StartsWith(name, StringComparison.OrdinalIgnoreCase)
            && index + name.Length < html.Length
            && html[index + name.Length] is ' ' or '\t' or '\n' or '\f' or '\r' or '/' or '>';
    }

    private static IEnumerable<(string Name, byte[] Data)> GetScriptSeeds()
    {
        yield return FuzzSeed.FromText("script", "for (var i = 0; i<scripts.length; i++) { }");
        yield return FuzzSeed.FromText("closing-tag", "var html = '<script></SCRIPT>';");
        yield return FuzzSeed.FromText("double-escaped", "var html = '<!-- <script>';");
        yield return FuzzSeed.FromText("double-escaped-attributes", "var html = '<!--<SCRIPT src=a>';");
        yield return FuzzSeed.FromText("backslashes", "var html = '<!-- \\<script> \\\\<script/>';");
        yield return FuzzSeed.FromText("closed-comment", "var html = '<!-- <script></script> --><script>';");
        yield return FuzzSeed.FromText("empty-comments", "var html = '<!--><script> <!---><script>';");
        yield return FuzzSeed.FromText("html-like-comment", "<!-- comment\nif (a<!--b) { }\n//-->");
        yield return FuzzSeed.FromText("json", """{"html":"<!-- <script></script>"}""");
    }

    private static IEnumerable<(string Name, byte[] Data)> GetStyleSeeds()
    {
        yield return FuzzSeed.FromText("rule", "body { color: red }");
        yield return FuzzSeed.FromText("closing-tag", "a::before { content: '</style>' '</STYLE >' }");
        yield return FuzzSeed.FromText("escaped", "a::before { content: '<\\/style>' }");
    }
}
