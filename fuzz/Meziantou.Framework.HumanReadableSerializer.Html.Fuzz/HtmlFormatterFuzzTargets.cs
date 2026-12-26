using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using Meziantou.Framework.Fuzzing;
using Meziantou.Framework.HumanReadable;
using Meziantou.Framework.HumanReadable.ValueFormatters;
using WebDocumentFragment = Meziantou.Framework.WebPlatform.Dom.DocumentFragment;
using WebElement = Meziantou.Framework.WebPlatform.Dom.Element;
using WebHtmlDocumentParser = Meziantou.Framework.WebPlatform.HtmlDocumentParser;
using WebHtmlFormatter = Meziantou.Framework.WebPlatform.Formatting.HtmlFormatter;

namespace Meziantou.Framework.HumanReadableSerializerHtmlFuzz;

/// <summary>Formats HTML texts, and table fragments built from the input whose formatted text is known.</summary>
public static partial class HtmlFormatterFuzzTargets
{
    private const int OrderAttributesFlag = 1;
    private const int SimpleQuoteFlag = 2;
    private const int RedactNonceFlag = 4;

    private static readonly HumanReadableSerializerOptions[] Options = CreateOptions();

    private static readonly string[] AttributeNames = ["id", "class", "nonce", "z", "a", "hx-swap-oob"];
    private static readonly string[] AttributeValues = ["", "a", "1 2", "'", "\"", "<b>", "&amp;", "&", "\u00A0", "<tr>", "é"];
    private static readonly string[] Texts = ["", "1", "a b", "é", "<", "&", "\u00A0", ">", "\"'"];

    private static readonly string[] Tokens =
    [
        "<table>", "</table>", "</br>", "<form>", "</form>", "<caption>", "<colgroup>", "<col>", "<thead>", "<tbody>", "<tfoot>", "<tr>", "</tr>", "<td>", "</td>", "<th>", "<div>", "</div>", "<span>", "<br>", "<img ", "<p>", "</p>",
        "<html>", "<head>", "<body>", "<!DOCTYPE html>", "<template>", "<script>", "</script>", "<!--", "-->", " id=1", " nonce=\"a\"", " a='b'", "&amp;", "&lt;", "&#13;", "/>", " ", "\n",
    ];

    // The values of the unit tests
    private static readonly string[] Examples =
    [
        "dummy", "<p z='1' a=2 nonce=abc>test</p>", "<p id='greeting' class=intro nonce=r4nd0m>Hello<br/>world &amp; all</p>", """<p nonce="value" z='"' a=2 d="3">test</p>""", """<p title="it's &amp; <b>">test</p>""",
        """<!DOCTYPE html><html lang=en><head><title>Test</title></head><body><p z=1 a=2>line<br/>break</p></body></html>""", """<template><script nonce="value" z=1 a=2></script></template>""",
        "<tr><td>1</td><td>2</td></tr>", "<td>1</td>", "<TH>1", "<thead><tr><th>h</th></tr></thead>", "<tbody><tr><td>a</tbody><tfoot><tr><td>b", "<caption>x</caption>", "<col span=2>", "<colgroup><col></colgroup>",
        "<tr hx-swap-oob=true id=r1><td>x</td></tr>", "\t<!--c--><tr><td>a</td></tr>", "<table><tr><td>a</table>", "<div>a</div><tr><td>b</td></tr>", "<tr>a<td>b", "<table><div>a</div><tr><td><table><td>b", "<span><br><img src=a>",
        "</br><table><tr><td>a</table>", "</p><table><tr><td>a</table>", "<form><table><tr><td><form>a</table></form>", "</br><!--<tr>-->a",
    ];

    // A value with one of these tags is parsed as a document
    [GeneratedRegex("<(?:!doctype|html|head|body)[\t\n\f\r />]", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, matchTimeoutMilliseconds: 10_000)]
    private static partial Regex DocumentTagRegex();

    // The parser can move or duplicate the other elements when it parses its own output, as the HTML specification says about the serialization
    // of a fragment: the formatting elements (<a>, <b>...), <p>, the headings, the forms, the lists, the raw text elements, the foreign elements.
    // The serializer writes the Unicode line separators as line breaks, which split the name of an attribute.
    [GeneratedRegex(@"\A(?>[^<\u0085\u2028\u2029]+|<(?![a-zA-Z/!?])|</?(?:table|caption|colgroup|col|thead|tbody|tfoot|tr|td|th|div|span|br|img)(?=[ \t\n\f\r/>]))*\z", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, matchTimeoutMilliseconds: 10_000)]
    private static partial Regex StableHtmlRegex();

    /// <summary>The input is an option byte (bit 0: order the attributes; bit 1: use simple quotes; bit 2: redact the nonces) followed by an HTML text.</summary>
    [FuzzTarget("human-readable-serializer-html")]
    [FuzzSeedSource(nameof(GetTextSeeds))]
    [FuzzDictionary(nameof(Tokens))]
    internal static void FormatHtml(byte flags, string text)
    {
        flags &= 7;
        var output = Format(text, flags);
        if (!DocumentTagRegex().IsMatch(text) && !HasTablePart(Parse(text, "template")))
        {
            using var writer = new HumanReadableTextWriter(Options[0]);
            writer.WriteValue(WebHtmlFormatter.Default.Format(Parse(text, "body")));
            FuzzAssert.Equal(writer.ToString(), Format(text, 0), "A fragment that is not a part of a table is not parsed as the content of a page");
        }

        if (!StableHtmlRegex().IsMatch(text))
            return;

        FuzzAssert.Equal(output, Format(output, flags), "Formatting the HTML again changes it");

        // The options only change the way the same tree is written
        var defaultOutput = Format(text, 0);
        FuzzAssert.Equal(output, Format(defaultOutput, flags), "The HTML is not formatted as its default format");
        if ((flags & (OrderAttributesFlag | RedactNonceFlag)) == 0)
        {
            FuzzAssert.Equal(defaultOutput, Format(output, 0), "The option changes the HTML");
        }
    }

    /// <summary>
    /// The input is an option byte (see <see cref="FormatHtml"/>), the byte of the first tag, then the bytes that describe the rows, the cells, their attributes and their text.
    /// The fragment is a part of a table without its table element, as a partial view returns it.
    /// </summary>
    [FuzzTarget("human-readable-serializer-html-table-fragment", MaxLength = 512)]
    [FuzzSeedSource(nameof(GetFragmentSeeds))]
    internal static void FormatTableFragment(byte flags, byte root, ReadOnlySpan<byte> data)
    {
        flags &= 7;
        var html = new StringBuilder();
        var expected = new StringBuilder();
        do
        {
            switch (root % 7)
            {
                case 0:
                    AppendRow(ref data);
                    break;

                case 1:
                    AppendCell(ref data);
                    break;

                case 2:
                    AppendSection("thead", ref data);
                    break;

                case 3:
                    AppendSection("tbody", ref data);
                    break;

                case 4:
                    AppendSection("tfoot", ref data);
                    break;

                case 5:
                    AppendStartTag("caption", ref data);
                    AppendText(ref data);
                    AppendEndTag("caption", isOptional: false, ref data);
                    break;

                default:
                    AppendStartTag("col", ref data);
                    break;
            }
        }
        while (!data.IsEmpty && root % 7 is not 5);

        var input = html.ToString();
        var output = Format(input, flags);
        FuzzAssert.Equal(expected.ToString(), output, "The fragment is not written with its tags: " + input);
        FuzzAssert.Equal(output, Format(output, flags), "Formatting the fragment again changes it");

        void AppendSection(string name, ref ReadOnlySpan<byte> data)
        {
            AppendStartTag(name, ref data);
            for (var i = FuzzReader.ReadByte(ref data) % 3; i > 0; i--)
            {
                AppendRow(ref data);
            }

            AppendEndTag(name, isOptional: true, ref data);
        }

        void AppendRow(ref ReadOnlySpan<byte> data)
        {
            AppendStartTag("tr", ref data);
            for (var i = FuzzReader.ReadByte(ref data) % 3; i > 0; i--)
            {
                AppendCell(ref data);
            }

            AppendEndTag("tr", isOptional: true, ref data);
        }

        void AppendCell(ref ReadOnlySpan<byte> data)
        {
            var name = FuzzReader.ReadByte(ref data) % 2 is 0 ? "td" : "th";
            AppendStartTag(name, ref data);
            AppendText(ref data);
            AppendEndTag(name, isOptional: true, ref data);
        }

        void AppendText(ref ReadOnlySpan<byte> data)
        {
            var text = FuzzReader.Pick(Texts, FuzzReader.ReadByte(ref data));
            html.Append(EscapeInput(text));
            expected.Append(text.Replace("&", "&amp;", StringComparison.Ordinal).Replace("\u00A0", "&nbsp;", StringComparison.Ordinal).Replace("<", "&lt;", StringComparison.Ordinal).Replace(">", "&gt;", StringComparison.Ordinal));
        }

        // The parser closes these elements at the next tag, or at the end of the text
        void AppendEndTag(string name, bool isOptional, ref ReadOnlySpan<byte> data)
        {
            if (!isOptional || FuzzReader.ReadByte(ref data) % 2 is 0)
            {
                html.Append("</").Append(name).Append('>');
            }

            expected.Append("</").Append(name).Append('>');
        }

        void AppendStartTag(string name, ref ReadOnlySpan<byte> data)
        {
            var isUpperCase = FuzzReader.ReadByte(ref data) % 2 is 1;
            html.Append('<').Append(isUpperCase ? name.ToUpperInvariant() : name);
            expected.Append('<').Append(name);

            var attributes = new List<(string Name, string Value)>();
            for (var i = FuzzReader.ReadByte(ref data) % 4; i > 0; i--)
            {
                var attributeName = FuzzReader.Pick(AttributeNames, FuzzReader.ReadByte(ref data));
                var attributeValue = FuzzReader.Pick(AttributeValues, FuzzReader.ReadByte(ref data));
                var quote = FuzzReader.ReadByte(ref data) % 2 is 0 ? '"' : '\'';
                html.Append(' ').Append(attributeName).Append('=').Append(quote).Append(EscapeInput(attributeValue)).Append(quote);

                // The parser keeps the first attribute with a given name
                if (!attributes.Exists(attribute => attribute.Name == attributeName))
                {
                    attributes.Add((attributeName, attributeValue));
                }
            }

            html.Append('>');

            if ((flags & OrderAttributesFlag) != 0)
            {
                attributes.Sort((a, b) => string.CompareOrdinal(a.Name, b.Name));
            }

            foreach (var (attributeName, attributeValue) in attributes)
            {
                var value = attributeName is "nonce" && (flags & RedactNonceFlag) != 0 ? "[redacted]" : attributeValue;
                var (quote, escapedQuote) = (flags & SimpleQuoteFlag) != 0 ? ('\'', "&#39;") : ('"', "&quot;");
                expected.Append(' ').Append(attributeName).Append('=').Append(quote);
                expected.Append(value.Replace("&", "&amp;", StringComparison.Ordinal).Replace("\u00A0", "&nbsp;", StringComparison.Ordinal).Replace("<", "&lt;", StringComparison.Ordinal).Replace(">", "&gt;", StringComparison.Ordinal).Replace(quote.ToString(), escapedQuote, StringComparison.Ordinal));
                expected.Append(quote);
            }

            expected.Append('>');
        }

        static string EscapeInput(string value) => string.Concat(value.Select(c => c is '&' or '<' or '"' or '\'' ? string.Create(CultureInfo.InvariantCulture, $"&#{(int)c};") : c.ToString()));
    }

    private static WebDocumentFragment Parse(string html, string context) => new WebHtmlDocumentParser().ParseFragment(html, WebHtmlDocumentParser.ParseDocument("").CreateElement(context));

    private static bool HasTablePart(WebDocumentFragment fragment)
    {
        for (var child = fragment.FirstChild; child is not null; child = child.NextSibling)
        {
            if (child is WebElement { LocalName: "caption" or "col" or "colgroup" or "tbody" or "td" or "tfoot" or "th" or "thead" or "tr" })
                return true;
        }

        return false;
    }

    private static string Format(string html, int flags)
    {
        using var writer = new HumanReadableTextWriter(Options[flags]);
        writer.WriteFormattedValue(ValueFormatter.HtmlMediaTypeName, html);
        return writer.ToString();
    }

    private static HumanReadableSerializerOptions[] CreateOptions()
    {
        var result = new HumanReadableSerializerOptions[8];
        for (var i = 0; i < result.Length; i++)
        {
            result[i] = new HumanReadableSerializerOptions().AddHtmlFormatter(new HtmlFormatterOptions
            {
                OrderAttributes = (i & OrderAttributesFlag) != 0,
                AttributeQuote = (i & SimpleQuoteFlag) != 0 ? HtmlAttributeQuote.SimpleQuote : HtmlAttributeQuote.DoubleQuote,
                RedactContentSecurityPolicyNonce = (i & RedactNonceFlag) != 0,
            });
            result[i].MakeReadOnly();
        }

        return result;
    }

    private static IEnumerable<(string Name, byte[] Data)> GetTextSeeds()
    {
        for (var i = 0; i < Examples.Length; i++)
        {
            for (var flags = 0; flags < Options.Length; flags++)
            {
                yield return FuzzSeed.FromText(FormattableString.Invariant($"example-{i}-options-{flags}"), [(byte)flags], Examples[i]);
            }
        }
    }

    private static IEnumerable<(string Name, byte[] Data)> GetFragmentSeeds()
    {
        for (byte root = 0; root < 7; root++)
        {
            for (byte flags = 0; flags < Options.Length; flags++)
            {
                // Each value is the number of attributes, of rows and of cells, or the index of a name or a value, depending on its position
                yield return (FormattableString.Invariant($"root-{root}-options-{flags}"), [flags, root, 0, 3, 3, 1, 0, 2, 5, 1, 0, 4, 0, 2, 1, 1, 0, 1, 1, 0, 0, 2, 1, 0, 3, 0, 1]);
                yield return (FormattableString.Invariant($"root-{root}-empty-{flags}"), [flags, root]);
            }
        }
    }
}
