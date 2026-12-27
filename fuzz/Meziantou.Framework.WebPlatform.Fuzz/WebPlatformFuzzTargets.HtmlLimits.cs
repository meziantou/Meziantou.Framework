using System.Globalization;
using Meziantou.Framework.Fuzzing;
using Meziantou.Framework.WebPlatform.Dom;

namespace Meziantou.Framework.WebPlatform.Fuzz;

/// <summary>
/// The target of the limits of the HTML parser: byte 0 is <c>MaxElementCount</c>, byte 1 is <c>MaxTotalAttributeLength</c>
/// divided by 4, then the markup, parsed as a document and as a fragment. The parser either throws, or creates elements that
/// are within the limits, the copies of the selected options included. The normalization of the result merges the texts.
/// </summary>
public static partial class WebPlatformFuzzTargets
{
    private const int HtmlLimitsMaxLength = 4096;

    private static string[] HtmlLimitsTokens =>
    [
        "<select><button><selectedcontent></selectedcontent></button><option selected><template>", "<select multiple><selectedcontent></selectedcontent><option>", "<selectedcontent></selectedcontent>", "<option selected>", "</option>", "</select>",
        "</template>", "<i class=a>", "<li><nobr><dd>", "<a href=x><h1>", "<template shadowrootmode=open shadowrootclonable>",
    ];

    [FuzzTarget("webplatform-html-limits", MaxLength = HtmlLimitsMaxLength)]
    [FuzzSeedSource(nameof(GetHtmlLimitsSeeds))]
    [FuzzDictionary(nameof(HtmlTokens))]
    [FuzzDictionary(nameof(HtmlLimitsTokens))]
    public static void HtmlLimits(byte maxElementCountByte, byte maxTotalAttributeLengthByte, string input)
    {
        var options = new HtmlParserOptions { MaxElementCount = maxElementCountByte, MaxTotalAttributeLength = maxTotalAttributeLengthByte * 4 };
        try
        {
            // The root html element is not counted
            Check(HtmlDocumentParser.ParseDocument(input, options), uncountedElements: 1);
        }
        catch (HtmlParserLimitExceededException)
        {
        }

        try
        {
            Check(new HtmlDocumentParser(options).ParseFragment(input, HtmlDocumentParser.ParseDocument("<!DOCTYPE html>").Body!), uncountedElements: 0);
        }
        catch (HtmlParserLimitExceededException)
        {
        }

        void Check(Node root, int uncountedElements)
        {
            var (elementCount, attributeLength) = Measure(root);
            FuzzAssert.True(elementCount - uncountedElements <= options.MaxElementCount, $"The parser creates {elementCount.ToString(CultureInfo.InvariantCulture)} elements with a limit of {options.MaxElementCount}");
            FuzzAssert.True(attributeLength <= options.MaxTotalAttributeLength || root is Document, $"The attributes have {attributeLength.ToString(CultureInfo.InvariantCulture)} characters with a limit of {options.MaxTotalAttributeLength}");

            var text = root is Document document ? document.DocumentElement?.TextContent : root.TextContent;
            root.Normalize();
            FuzzAssert.Equal(text, root is Document normalized ? normalized.DocumentElement?.TextContent : root.TextContent, "The normalization changes the text");
            for (var node = root.FirstChild; node is not null; node = node.GetNextInTreeOrder(root))
            {
                FuzzAssert.True(node is CDataSection or not Text { Length: 0 }, "The normalization keeps an empty text");
                FuzzAssert.True(node is CDataSection or not Text || node.NextSibling is CDataSection or not Text, "The normalization keeps two adjacent texts");
            }
        }

        static (int ElementCount, long AttributeLength) Measure(Node root)
        {
            var elementCount = 0;
            var attributeLength = 0L;
            var pending = new Stack<Node>([root]);
            while (pending.TryPop(out var node))
            {
                if (node is Element element)
                {
                    elementCount++;
                    foreach (var attribute in element.Attributes)
                    {
                        attributeLength += attribute.Name.Length + attribute.Value.Length;
                    }

                    if (element.AttachedShadowRoot is { } shadowRoot)
                    {
                        pending.Push(shadowRoot);
                    }

                    if (element is HtmlTemplateElement template)
                    {
                        pending.Push(template.Content);
                    }
                }

                for (var child = node.FirstChild; child is not null; child = child.NextSibling)
                {
                    pending.Push(child);
                }
            }

            return (elementCount, attributeLength);
        }
    }

    private static IEnumerable<(string Name, byte[] Data)> GetHtmlLimitsSeeds()
    {
        const string Select = "<select><button><selectedcontent></selectedcontent></button><option selected>";
        string[] values =
        [
            Select + "<i class=a>b</i></select>",
            string.Concat(Enumerable.Repeat(Select + "<template>", 10)) + "<i>a</i>",
            string.Concat(Enumerable.Repeat("<select multiple><selectedcontent></selectedcontent><selectedcontent></selectedcontent><option selected><template>", 8)) + "<i>a</i>",
            Select + "<div><template shadowrootmode=open shadowrootclonable><i class=a>b</i></template></div></select>",
            Select + "<svg><script></script><g/></svg><iframe></iframe>a</select>",
            string.Concat(Enumerable.Repeat("<li><nobr><dd>a", 20)),
            string.Concat(Enumerable.Repeat("<b><a href=x><h1>a", 20)),
            "<p><b class=a>" + string.Concat(Enumerable.Repeat("<p>x", 20)),
            "<table>a<tr>b<td>c</table>",
        ];
        byte[][] limits = [[255, 255], [40, 255], [255, 8]];
        for (var i = 0; i < values.Length; i++)
        {
            for (var j = 0; j < limits.Length; j++)
            {
                yield return FuzzSeed.FromText(string.Create(CultureInfo.InvariantCulture, $"html-limits-{i}-{j}"), limits[j], values[i]);
            }
        }
    }
}
