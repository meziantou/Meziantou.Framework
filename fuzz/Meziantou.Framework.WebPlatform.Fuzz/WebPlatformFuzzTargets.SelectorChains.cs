using System.Globalization;
using System.Text;
using Meziantou.Framework.Fuzzing;
using Meziantou.Framework.WebPlatform.Dom;

namespace Meziantou.Framework.WebPlatform.Fuzz;

/// <summary>
/// The target of the selectors with many combinators, on elements with several classes. The bytes of the input describe a tree,
/// the values of the class attributes, and the compound selectors and the combinators of a selector. The queries and matches()
/// are compared with a reference implementation that computes the set of the elements that match each prefix of the selector.
/// </summary>
public static partial class WebPlatformFuzzTargets
{
    private const int SelectorChainsMaxLength = 80;

    private static readonly string[] SelectorChainsClassValues = ["a", "", "b", "a b", " a\tb ", "A", "aa", "b\na", "a\u00A0b"];

    /// <summary>The compound selectors, with their local name and their classes.</summary>
    private static readonly (string Text, string? LocalName, string[] Classes)[] SelectorChainsCompounds =
    [
        (".a", null, ["a"]), ("div", "div", []), ("*", null, []), (".b", null, ["b"]), (".a.b", null, ["a", "b"]), ("div.a", "div", ["a"]), (".A", null, ["A"]), (@".a\ b", null, ["a b"]), ("p", "p", []),
    ];

    [FuzzTarget("webplatform-selector-chains", MaxLength = 384)]
    [FuzzSeedSource(nameof(GetSelectorChainsSeeds))]
    public static void SelectorChains(ReadOnlySpan<byte> data)
    {
        var reader = new NestedSelectorReader(data);
        var quirks = reader.Read(4) == 3;
        var document = HtmlDocumentParser.ParseDocument((quirks ? "" : "<!DOCTYPE html>") + "<head><style></style></head><body></body>");
        var tree = new NestedSelectorTree(document, ref reader);
        foreach (var element in tree.Elements)
        {
            var value = reader.Read(SelectorChainsClassValues.Length + 1);
            if (value < SelectorChainsClassValues.Length)
            {
                element.SetAttribute("class", SelectorChainsClassValues[value]);
            }
            else
            {
                // The classes of an attribute that has a node are not cached in the same place
                element.SetAttribute("class", "b a");
                _ = element.GetAttributeNode("class");
            }
        }

        // One combinator and one compound selector are often repeated: the long chains rarely match otherwise
        var length = 1 + reader.Read(SelectorChainsMaxLength);
        var repeated = reader.Read(2) == 0;
        var builder = new StringBuilder();
        var expected = 0UL;
        var compound = SelectorChainsCompounds[0];
        var combinator = ' ';
        for (var i = 0; i < length; i++)
        {
            if (i <= 1 || !repeated)
            {
                compound = SelectorChainsCompounds[reader.Read(SelectorChainsCompounds.Length)];
                combinator = " >~+"[reader.Read(4)];
            }

            var matches = tree.Where((Element element) => MatchesSelectorChainsCompound(element, compound.LocalName, compound.Classes, quirks));
            expected = i == 0 ? matches : tree.GetRelated(expected, combinator) & matches;
            builder.Append(i == 0 ? "" : $" {combinator} ").Append(compound.Text);
        }

        var text = builder.ToString();
        var query = document.QuerySelectorAll(text).Cast<Element>().ToHashSet();
        for (var i = 0; i < tree.Elements.Count; i++)
        {
            var element = tree.Elements[i];
            var isMatch = NestedSelectorTree.Contains(expected, i);
            FuzzAssert.Equal(isMatch, query.Contains(element), $"querySelectorAll({text}) for the element {i.ToString(CultureInfo.InvariantCulture)} of {document.DocumentElement!.OuterHtml}");
            FuzzAssert.Equal(isMatch, element.Matches(text), $"matches({text}) for the element {i.ToString(CultureInfo.InvariantCulture)} of {document.DocumentElement!.OuterHtml}");
        }
    }

    private static bool MatchesSelectorChainsCompound(Element element, string? localName, string[] classes, bool quirks)
    {
        if (localName is not null && element.LocalName != localName)
            return false;

        var names = element.ClassName.Split([' ', '\t', '\n', '\f', '\r'], StringSplitOptions.RemoveEmptyEntries);
        return classes.All(name => names.Contains(name, quirks ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal));
    }

    private static IEnumerable<(string Name, byte[] Data)> GetSelectorChainsSeeds()
    {
        // A chain of elements, or the children of the body, all with the class "a": the last elements match
        foreach (var (name, isSibling, combinator) in new (string, bool, byte)[] { ("descendant", false, 0), ("child", false, 1), ("subsequent-sibling", true, 2), ("next-sibling", true, 3) })
        {
            foreach (var length in new byte[] { 1, 34, 45 })
            {
                var data = new List<byte> { 0, 38 };
                for (var i = 0; i < 38; i++)
                {
                    data.AddRange([isSibling ? (byte)0 : (byte)i, 0, 0]);
                }

                data.AddRange(Enumerable.Repeat((byte)0, 42));
                data.AddRange([length, 0, 0, combinator, 0, combinator]);
                yield return ($"selector-chains-{name}-{length.ToString(CultureInfo.InvariantCulture)}", [.. data]);
            }
        }

        // Other classes, compound selectors and combinators
        foreach (var mode in new byte[] { 0, 3 })
        {
            yield return ($"selector-chains-mixed-{mode.ToString(CultureInfo.InvariantCulture)}", [mode, 30, .. Enumerable.Range(0, 90).Select(i => (byte)(i % 3 == 0 ? i / 4 : i)), .. Enumerable.Range(0, 34).Select(i => (byte)i), 5, 1, 0, 0, 3, 1, 4, 0, 5, 3, 6, 2, 0, 1]);
        }
    }
}
