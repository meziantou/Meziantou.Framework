using System.Globalization;
using System.Text;
using Meziantou.Framework.Fuzzing;
using Meziantou.Framework.WebPlatform.Dom;

namespace Meziantou.Framework.WebPlatform.Fuzz;

/// <summary>
/// The target of the selectors that depend on the siblings of an element (the <c>:*-of-type</c> pseudo-classes and the
/// <c>:has()</c> with a sibling combinator), whose indexes are cached for the large parents: each character of the input
/// appends a child to a parent (<c>p</c>, <c>s</c> for a span, <c>i</c>, <c>b</c>, or a space for a text node), removes one
/// (<c>-</c>) or moves the last one first (<c>&lt;</c>). The matching is compared with the siblings counted one by one before
/// each mutation and at the end, and the queries and the computed styles (whose elements share the results of their siblings)
/// with the elements matched one by one.
/// </summary>
public static partial class WebPlatformFuzzTargets
{
    private const int SiblingSelectorsMaxLength = 256;

    private static readonly string[] SharedSiblingSelectors =
    [
        "p:last-of-type", "span:nth-of-type(odd)", "div > :has(~ b)", ":only-of-type", "p ~ span", "i ~ b ~ p", ":nth-child(odd of p, i)", ":nth-last-child(2 of span)", ":has(~ p)", ":has(~ b ~ i)", ":has(~ i + b)", ":not(:has(~ span))",
        "b + p ~ i", "div > b ~ :nth-child(even of i ~ p)",
    ];

    /// <summary>The style sheet whose rule n sets the custom property <c>--n</c> of the elements that match the n-th selector.</summary>
    private static readonly string SharedSiblingSelectorsStyleSheet = string.Concat(SharedSiblingSelectors.Select((selector, i) => string.Create(CultureInfo.InvariantCulture, $"div {selector.Replace("div > ", "", StringComparison.Ordinal)} {{ --{i}: 1 }} ")));

    private static string[] SiblingSelectorsTokens => ["p", "s", "i", "b", " ", "-", "<", "pppppppppppppppppppppppppppppppp"];

    [FuzzTarget("webplatform-sibling-selectors")]
    [FuzzSeedSource(nameof(GetSiblingSelectorsSeeds))]
    [FuzzDictionary(nameof(SiblingSelectorsTokens))]
    public static void SiblingSelectors(string input)
    {
        if (input.Length > SiblingSelectorsMaxLength)
        {
            input = input[..SiblingSelectorsMaxLength];
        }

        var document = HtmlDocumentParser.ParseDocument("<!DOCTYPE html><style>" + SharedSiblingSelectorsStyleSheet + "</style><div></div>");
        var parent = document.QuerySelector("div")!;
        for (var i = 0; i < input.Length; i++)
        {
            switch (input[i])
            {
                case 'p':
                    parent.AppendChild(document.CreateElement("p"));
                    break;
                case 's':
                    parent.AppendChild(document.CreateElement("span"));
                    break;
                case 'i':
                    parent.AppendChild(document.CreateElement("i"));
                    break;
                case 'b':
                    parent.AppendChild(document.CreateElement("b"));
                    break;
                case ' ':
                    parent.AppendChild(document.CreateTextNode(" "));
                    break;
                case '-' when parent.FirstChild is not null:
                    AssertSiblingSelectors(parent);
                    parent.RemoveChild(parent.ChildNodes[(int)((uint)i % parent.ChildNodes.Length)]);
                    break;
                case '<' when parent.LastChild is not null:
                    AssertSiblingSelectors(parent);
                    parent.InsertBefore(parent.LastChild, parent.FirstChild);
                    break;
            }
        }

        AssertSiblingSelectors(parent);
    }

    private static void AssertSiblingSelectors(Element parent)
    {
        var children = parent.Children.Cast<Element>().ToArray();
        for (var i = 0; i < children.Length; i++)
        {
            var child = children[i];
            var before = 0;
            var after = 0;
            for (var j = 0; j < children.Length; j++)
            {
                if (j != i && children[j].LocalName == child.LocalName)
                {
                    if (j < i)
                    {
                        before++;
                    }
                    else
                    {
                        after++;
                    }
                }
            }

            var position = $"for the child {i.ToString(CultureInfo.InvariantCulture)} of {children.Length.ToString(CultureInfo.InvariantCulture)} ({child.LocalName})";
            FuzzAssert.Equal(before == 0, child.Matches(":first-of-type"), ":first-of-type " + position);
            FuzzAssert.Equal(after == 0, child.Matches(":last-of-type"), ":last-of-type " + position);
            FuzzAssert.Equal(before == 0 && after == 0, child.Matches(":only-of-type"), ":only-of-type " + position);
            FuzzAssert.Equal(before % 3 == 1, child.Matches(":nth-of-type(3n+2)"), ":nth-of-type(3n+2) " + position);
            FuzzAssert.Equal(after == 1, child.Matches(":nth-last-of-type(2)"), ":nth-last-of-type(2) " + position);
            FuzzAssert.Equal(i == children.Length - 1, child.Matches(":last-child"), ":last-child " + position);
            FuzzAssert.Equal(children.Skip(i + 1).Any(e => e.LocalName == "p"), child.Matches(":has(~ p)"), ":has(~ p) " + position);
            FuzzAssert.Equal(i + 1 < children.Length && children[i + 1].LocalName == "span", child.Matches(":has(+ span)"), ":has(+ span) " + position);
            FuzzAssert.Equal(i + 2 < children.Length && children[i + 2].LocalName == "i", child.Matches(":has(+ * + i)"), ":has(+ * + i) " + position);
            FuzzAssert.Equal(children.Skip(i + 1).SkipWhile(e => e.LocalName != "b").Skip(1).Any(e => e.LocalName == "i"), child.Matches(":has(~ b ~ i)"), ":has(~ b ~ i) " + position);
            FuzzAssert.Equal(Enumerable.Range(i + 1, Math.Max(0, children.Length - i - 2)).Any(j => children[j].LocalName == "i" && children[j + 1].LocalName == "b"), child.Matches(":has(~ i + b)"), ":has(~ i + b) " + position);
            FuzzAssert.Equal(children.Skip(i + 2).Any(e => e.LocalName == "p"), child.Matches(":has(+ * ~ p)"), ":has(+ * ~ p) " + position);
        }

        // The queries and the rules of the style sheet match the same elements as the elements one by one
        var engine = parent.OwnerDocument!.GetStyleEngine();
        for (var i = 0; i < SharedSiblingSelectors.Length; i++)
        {
            var selector = SharedSiblingSelectors[i];
            var expected = children.Where(e => e.Matches(selector)).ToArray();
            FuzzAssert.True(expected.SequenceEqual(parent.QuerySelectorAll(selector).Cast<Element>()), $"The query {selector} does not match the elements that match it");

            var property = "--" + i.ToString(CultureInfo.InvariantCulture);
            FuzzAssert.True(expected.SequenceEqual(children.Where(e => engine.GetStyle(e).GetCustomPropertyValue(property) is not null)), $"The rule {selector} does not apply to the elements that match it");
        }
    }

    private static IEnumerable<(string Name, byte[] Data)> GetSiblingSelectorsSeeds()
    {
        string[] values =
        [
            "psibpsib",
            "p s i b p s i b",
            string.Concat(Enumerable.Repeat("psi ", 20)) + "b",
            string.Concat(Enumerable.Repeat("pspi", 12)) + "-<-<bsi",
            string.Concat(Enumerable.Repeat("p", 40)) + "s" + string.Concat(Enumerable.Repeat("-", 10)) + "<<",
            string.Concat(Enumerable.Repeat("sb ip", 10)) + "<--<",
        ];
        for (var i = 0; i < values.Length; i++)
        {
            yield return ("sibling-selectors-" + i.ToString(CultureInfo.InvariantCulture), Encoding.UTF8.GetBytes(values[i]));
        }
    }
}
