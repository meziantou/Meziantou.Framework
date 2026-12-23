using System.Globalization;
using System.Net;
using System.Text;
using System.Text.RegularExpressions;
using Meziantou.Framework.Fuzzing;

namespace Meziantou.Framework.Templating.Html.Fuzz;

/// <summary>
/// A value written by a block that encodes it is read back from the HTML, and cannot add a tag nor an attribute. A link has
/// an allowed scheme, as a browser reads it. The title is always one line. A block copies its expression in the generated code.
/// </summary>
public static class HtmlEmailFuzzTargets
{
    private const string InvalidUrl = "about:invalid";

    // The encoders write a surrogate that has no pair as U+FFFD
    private static readonly UTF8Encoding Utf8 = new(encoderShouldEmitUTF8Identifier: false);

    // The scheme of a URL, once the characters that the browsers ignore are removed (https://url.spec.whatwg.org/#scheme-start-state)
    private static readonly Regex SchemeRegex = new("^(?<scheme>[A-Za-z][A-Za-z0-9+.-]*):", RegexOptions.CultureInvariant, Timeout.InfiniteTimeSpan);

    private static readonly string[] AllowedSchemes = ["http", "https", "mailto", "tel", "cid"];

    private static readonly string[] Tokens =
    [
        "<", ">", "&", "\"", "'", "`", "=", " ", "\t", "\r", "\n", "\0", "\u0085", "\u00A0", "\u2028", "\u2029", "&lt;", "&#10;", "&#x3A;", "&nbsp;",
        "http:", "https://", "mailto:", "tel:", "cid:", "javascript:", "data:", ":", "/", "\\", "?", "#", "%",
    ];

    private static readonly string[] BlockTokens = ["#html ", "#attr ", "#url ", "#href ", "#", "html ", "cid ", "//", " ", "\n", "\"", "&lt;", "&#10;", "__output__.Write("];

    private static readonly HtmlEmailTemplate Template = new();

    // Compiled once: the values cannot change the code
    private static readonly HtmlEmailTemplate TitleTemplate = CreateTitleTemplate();

    [FuzzTarget("html-email-values")]
    [FuzzSeedSource(nameof(GetValueSeeds))]
    [FuzzDictionary(nameof(Tokens))]
    internal static void Values(string value)
    {
        var expected = Utf8.GetString(Utf8.GetBytes(value));

        var html = Write(output => output.WriteHtmlEncode(value));
        FuzzAssert.False(html.AsSpan().ContainsAny("<>\"'"), $"The text can add a tag: {html}");
        FuzzAssert.Equal(expected, HtmlDecode(html), "The text is not read back");

        var attribute = Write(output => output.WriteHtmlAttributeEncode(value));
        AssertAttribute(attribute);
        FuzzAssert.Equal(expected, HtmlDecode(attribute), "The attribute is not read back");

        var url = Write(output => output.WriteUrlEncode(value));
        FuzzAssert.False(url.AsSpan().ContainsAny("<>\"'&#?/: "), $"The value can add a part to the URL: {url}");
        FuzzAssert.Equal(expected, Uri.UnescapeDataString(url), "The part of the URL is not read back");

        var href = Write(output => output.WriteHref(value));
        AssertAttribute(href);
        var decodedHref = HtmlDecode(href);
        var match = SchemeRegex.Match(NormalizeUrl(value));
        if (match.Success && !AllowedSchemes.Contains(match.Groups["scheme"].Value, StringComparer.OrdinalIgnoreCase))
        {
            FuzzAssert.Equal(InvalidUrl, decodedHref, "A link with another scheme is accepted");
        }
        else if (match.Success || !value.Contains(':', StringComparison.Ordinal))
        {
            FuzzAssert.Equal(expected, decodedHref, "A valid link is rejected");
        }
        else
        {
            FuzzAssert.True(decodedHref == InvalidUrl || decodedHref == expected, $"The link is changed: {decodedHref}");
        }
    }

    [FuzzTarget("html-email-title")]
    [FuzzSeedSource(nameof(GetValueSeeds))]
    [FuzzDictionary(nameof(Tokens))]
    internal static void Title(string value)
    {
        var html = TitleTemplate.Run(out var metadata, value);
        var title = metadata!.Title!;

        FuzzAssert.False(title.Any(c => char.IsControl(c) || c is '\u2028' or '\u2029'), $"The title is not a line of text: {FuzzText.Escape(title)}");
        FuzzAssert.False(title is [' ', ..] or [.., ' '] || title.Contains("  ", StringComparison.Ordinal), $"The spaces of the title are not normalized: {FuzzText.Escape(title)}");
        FuzzAssert.Equal(Write(output => output.WriteHtmlEncode(value)) + "\n", html, "The section changes the HTML");

        // Only the spaces change
        FuzzAssert.Equal(RemoveSpaces(HtmlDecode(html)), RemoveSpaces(title), "The title is not the content of the section");
    }

    /// <summary>The input is the text of a block.</summary>
    [FuzzTarget("html-email-block")]
    [FuzzSeedSource(nameof(GetBlockSeeds))]
    [FuzzDictionary(nameof(BlockTokens))]
    internal static void Block(string text)
    {
        var block = new MappedBlock(Template, text);
        var code = block.BuildCode();
        if (block.GetMapping(code) is not { } mapping)
        {
            FuzzAssert.Fail("The errors of the block have no position");
            return;
        }

        FuzzAssert.True(mapping.Length >= 0 && mapping.TextOffset >= 0 && mapping.TextOffset + mapping.Length <= text.Length, $"The position is out of the block: {mapping}");
        FuzzAssert.True(mapping.CodeOffset >= 0 && mapping.CodeOffset <= code.Length, $"The position is out of the code: {mapping}");

        var trimmedText = text.Trim();
        var isExpression = trimmedText is ['#', ..];
        var isContentIdentifier = trimmedText.StartsWith("cid ", StringComparison.Ordinal);
        FuzzAssert.Equal(isExpression || isContentIdentifier, block.WritesOutput, "The block does not say whether it writes a value");

        if (!isContentIdentifier && !trimmedText.StartsWith("html ", StringComparison.Ordinal))
        {
            FuzzAssert.Equal(text.Substring(mapping.TextOffset, mapping.Length), code.Substring(mapping.CodeOffset, mapping.Length), "The code is not at the position of the mapping");
        }
    }

    private static string Write(Action<HtmlEmailOutput> write)
    {
        using var writer = new StringWriter(CultureInfo.InvariantCulture);
        write(new HtmlEmailOutput(Template, writer));
        return writer.ToString();
    }

    private static void AssertAttribute(string html)
        => FuzzAssert.True(html.All(c => char.IsAsciiLetterOrDigit(c) || c is '&' or '#' or ';'), $"The value can end the attribute: {html}");

    private static string HtmlDecode(string html) => WebUtility.HtmlDecode(html);

    private static string NormalizeUrl(string url)
    {
        var start = 0;
        while (start < url.Length && url[start] <= ' ')
        {
            start++;
        }

        return string.Concat(url[start..].Where(c => c is not ('\t' or '\r' or '\n')));
    }

    private static string RemoveSpaces(string text) => string.Concat(text.Where(c => c is not (' ' or '\u2028' or '\u2029') && !char.IsControl(c)));

    private static HtmlEmailTemplate CreateTitleTemplate()
    {
        var template = new HtmlEmailTemplate { OutputType = typeof(HtmlEmailOutput) };
        template.Arguments.Add(new TemplateArgument("value", typeof(string)));
        template.Load("{{@begin_section title}}{{#html value}}\n{{@end_section}}");
        return template;
    }

    private static IEnumerable<(string Name, byte[] Data)> GetValueSeeds()
    {
        string[] values =
        [
            "", "John", "<b>&\"'`=", "a b\tc\r\nBcc: d", "\0\u0001\u007F\u0085\u00A0\u2028\u2029", "&lt;&#10;&amp;", "Zo\u00E9 \U0001F600",
            "https://example.com/?a=b&c=d#e", "HTTP://a", "mailto:a@b", "tel:1", "cid:a", "/a:b", "a/b:c", "?a:b", "//a:80",
            "javascript:alert(1)", "JaVaScRiPt:a", "java\tscript:a", " data:a", "\u0001javascript:a", "java\0script:a", "\u00A0javascript:a", ":a", "1a:b",
        ];
        for (var i = 0; i < values.Length; i++)
        {
            yield return FuzzSeed.FromText(string.Create(CultureInfo.InvariantCulture, $"value-{i}"), [], values[i]);
        }
    }

    private static IEnumerable<(string Name, byte[] Data)> GetBlockSeeds()
    {
        string[] texts = ["#html a", " #html   a ", "#attr a // b", "#url\na", "#href a", "#html", "# a", "#a", "#", "html if (1 &lt; 2) { }", "html a&#10;b", "cid logo.png", "cid a\"b", "foreach (var a in b) {", "", "html", " "];
        for (var i = 0; i < texts.Length; i++)
        {
            yield return FuzzSeed.FromText(string.Create(CultureInfo.InvariantCulture, $"block-{i}"), [], texts[i]);
        }
    }

    private sealed class MappedBlock(Template template, string text) : HtmlEmailCodeBlock(template, text, index: 0)
    {
        public CodeMapping? GetMapping(string code) => GetCodeMapping(code);
    }
}
