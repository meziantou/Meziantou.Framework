using System.Globalization;
using System.Text;
using Meziantou.Framework.Fuzzing;
using Meziantou.Framework.WebPlatform.Dom;

namespace Meziantou.Framework.WebPlatform.Fuzz;

/// <summary>
/// The target of the descendants searched by <c>:has()</c>, whose results are kept in the large documents: the first line of
/// the input is a list of characters that build a tree (<c>a</c>, <c>b</c>, <c>i</c> or <c>p</c> to open an element, <c>/</c>
/// to close it), and the second line builds the relative selector. The queries and the computed styles, whose elements share
/// these results, are compared with the elements matched one by one.
/// </summary>
public static partial class WebPlatformFuzzTargets
{
    private const int HasDescendantsMaxLength = 256;
    private const int HasDescendantsMaxSelectorLength = 12;

    // Enough elements for the queries to keep the results
    private static readonly string HasDescendantsPrefix = "<!DOCTYPE html><body>" + string.Concat(Enumerable.Repeat("<u></u>", 600));

    private static string[] HasDescendantsTokens => ["a", "b", "i", "p", "/", "\n", "a b", ">a b", "+a b", "~a b", "a>b", "a+b", "a~b", "*", ","];

    [FuzzTarget("webplatform-has-descendants", MaxLength = HasDescendantsMaxLength)]
    [FuzzSeedSource(nameof(GetHasDescendantsSeeds))]
    [FuzzDictionary(nameof(HasDescendantsTokens))]
    public static void HasDescendants(string input)
    {
        var separator = input.IndexOf('\n', StringComparison.Ordinal);
        if (separator < 0)
            return;

        var argument = input[(separator + 1)..];
        if (argument.Length > HasDescendantsMaxSelectorLength || argument.AsSpan().IndexOfAnyExcept("abip* >+~,") >= 0)
            return;

        var document = HtmlDocumentParser.ParseDocument(HasDescendantsPrefix);
        Node parent = document.Body!;
        foreach (var c in input.AsSpan(0, separator))
        {
            switch (c)
            {
                case 'a' or 'b' or 'i' or 'p':
                    parent = parent.AppendChild(document.CreateElement(c.ToString()));
                    break;
                case '/' when !ReferenceEquals(parent, document.Body):
                    parent = parent.ParentNode!;
                    break;
            }
        }

        var elements = document.QuerySelectorAll("*").Cast<Element>().ToArray();
        foreach (var selector in (string[])[$":has({argument})", $":has({argument}) b", $":not(:has({argument}))"])
        {
            Element[] matches;
            try
            {
                matches = [.. document.QuerySelectorAll(selector).Cast<Element>()];
            }
            catch (DomException)
            {
                return;
            }

            FuzzAssert.True(elements.Where(e => e.Matches(selector)).SequenceEqual(matches), $"The query {selector} does not match the elements that match it");
        }

        var style = document.CreateElement("style");
        style.TextContent = $":has({argument}) {{ --has: 1 }} :has({argument}) i {{ --descendant: 1 }}";
        document.Head!.AppendChild(style);
        var engine = document.GetStyleEngine();
        foreach (var element in elements)
        {
            if (element.LocalName is "a" or "b" or "p" or "body")
            {
                FuzzAssert.Equal(element.Matches($":is(:has({argument}), :has({argument}) *)"), engine.GetStyle(element).GetCustomPropertyValue("--has") is not null, $"The rule :has({argument}) of the element {element.LocalName}");
            }
        }
    }

    private static IEnumerable<(string Name, byte[] Data)> GetHasDescendantsSeeds()
    {
        string[] trees = ["abip", "ab/i//pa/b/ip", "aabb/i/p/a//bip/ab", string.Concat(Enumerable.Repeat("pa/b", 20)) + "i", string.Concat(Enumerable.Repeat("ab//", 20)) + "i"];
        string[] selectors = ["i", "a b", "a > b", "> a", "> a b", "> a > b", "a + b", "a ~ b i", "+ a b", "~ a b", "+ a + b i", "+ a ~ b i", "a b i", "a, > b i", "a b > i"];
        for (var i = 0; i < trees.Length; i++)
        {
            for (var j = 0; j < selectors.Length; j++)
            {
                yield return (string.Create(CultureInfo.InvariantCulture, $"has-descendants-{i}-{j}"), Encoding.UTF8.GetBytes(trees[i] + "\n" + selectors[j]));
            }
        }
    }
}
