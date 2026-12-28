using System.Globalization;
using System.Text;
using Meziantou.Framework.Fuzzing;
using Meziantou.Framework.WebPlatform.Dom;

namespace Meziantou.Framework.WebPlatform.Fuzz;

/// <summary>
/// The target of the pseudo-classes whose argument is a selector list (<c>:is()</c>, <c>:where()</c>, <c>:not()</c>,
/// <c>:has()</c>, <c>:nth-child(An+B of S)</c>) nested in each other, whose results are remembered by the matcher. The bytes of
/// the input describe a tree, a selector and changes of the classes of the elements. The queries and the computed styles,
/// updated after each change, are compared with a reference implementation that computes the set of the elements that match
/// each part of the selector.
/// </summary>
public static partial class WebPlatformFuzzTargets
{
    private const int NestedSelectorsMaxElements = 40;
    private const int NestedSelectorsMaxDepth = 12;

    [FuzzTarget("webplatform-nested-selectors", MaxLength = 256)]
    [FuzzSeedSource(nameof(GetNestedSelectorsSeeds))]
    public static void NestedSelectors(ReadOnlySpan<byte> data)
    {
        var reader = new NestedSelectorReader(data);
        var document = HtmlDocumentParser.ParseDocument("<!DOCTYPE html><head><style></style></head><body></body>");
        var tree = new NestedSelectorTree(document, ref reader);
        var builder = new StringBuilder();
        var selector = NestedSelectorList.Read(ref reader, NestedSelectorsMaxDepth, allowHas: true, relative: false);
        selector.Serialize(builder);
        var text = builder.ToString();
        document.QuerySelector("style")!.TextContent = text + " { order: 1 }";

        AssertNestedSelector(document, tree, selector, text);
        for (var i = 0; i < 8 && !reader.IsEmpty; i++)
        {
            tree.ToggleClass(reader.Read(tree.Elements.Count));
            AssertNestedSelector(document, tree, selector, text);
        }
    }

    private static void AssertNestedSelector(Document document, NestedSelectorTree tree, NestedSelectorList selector, string text)
    {
        var expected = selector.GetMatches(tree);
        var query = document.QuerySelectorAll(text).Cast<Element>().ToHashSet();
        var engine = document.GetStyleEngine();
        for (var i = 0; i < tree.Elements.Count; i++)
        {
            var element = tree.Elements[i];
            var matches = (expected & (1UL << i)) != 0;
            FuzzAssert.Equal(matches, element.Matches(text), $"matches({text}) for the element {i.ToString(CultureInfo.InvariantCulture)} of {document.DocumentElement!.OuterHtml}");
            FuzzAssert.Equal(matches, query.Contains(element), $"querySelectorAll({text}) for the element {i.ToString(CultureInfo.InvariantCulture)} of {document.DocumentElement!.OuterHtml}");
            FuzzAssert.Equal(matches ? "1" : "0", engine.GetStyle(element).GetComputedValue("order"), $"The style of the rule {text} for the element {i.ToString(CultureInfo.InvariantCulture)} of {document.DocumentElement!.OuterHtml}");
        }
    }

    private static IEnumerable<(string Name, byte[] Data)> GetNestedSelectorsSeeds()
    {
        // A chain of elements (each element is the child of the previous one), then the levels of the selector: each one is
        // the pseudo-class whose argument is the next level, followed by a combinator and "div" (:is(:is(div div) div) div)
        foreach (var (name, kind) in new (string, byte)[] { ("is", 1), ("where", 2), ("not", 3), ("nth-child", 4), ("has", 5) })
        {
            foreach (var levels in new[] { 1, 4, 11 })
            {
                foreach (var combinator in new byte[] { 0, 1 })
                {
                    var data = new List<byte> { 20 };
                    for (var i = 0; i < 20; i++)
                    {
                        data.AddRange([(byte)i, (byte)(i % 7 == 6 ? 1 : 0), (byte)(i % 2)]);
                    }

                    for (var i = 0; i < levels; i++)
                    {
                        // The number of selectors of the list, of combinators, the pseudo-class, and no simple selector before it.
                        // :has() is not nested in itself, and its argument starts with a combinator
                        var isHas = kind == 5;
                        data.AddRange(isHas && i == 1 ? [0, 0, 1] : [0, 1]);
                        data.AddRange([isHas && i > 0 ? (byte)1 : kind, 0, 0]);
                    }

                    data.AddRange(kind == 5 && levels == 1 ? [0, 0, 0, 0, 0] : [0, 0, 0, 0]);
                    for (var i = 0; i < levels; i++)
                    {
                        data.AddRange([combinator, 0, 0]);
                    }

                    // The elements whose class changes
                    data.AddRange([4, 8, 4, 15]);
                    yield return ($"nested-selectors-{name}-{(combinator == 0 ? "descendant" : "child")}-{levels.ToString(CultureInfo.InvariantCulture)}", [.. data]);
                }
            }
        }

        // Nothing matches the innermost list (:is(:is(.a div) div)) until the class of an element changes: all the ancestors are tried at each level
        foreach (var levels in new[] { 2, 3, 6 })
        {
            var data = new List<byte> { 36 };
            for (var i = 0; i < 36; i++)
            {
                data.AddRange([(byte)i, 0, 0]);
            }

            for (var i = 0; i < levels; i++)
            {
                data.AddRange([0, 1, 1, 0, 0]);
            }

            data.AddRange([0, 0, 0, 4]);
            for (var i = 0; i < levels; i++)
            {
                data.AddRange([0, 0, 0]);
            }

            data.AddRange([4, 4, 20]);
            yield return ($"nested-selectors-missing-{levels.ToString(CultureInfo.InvariantCulture)}", [.. data]);
        }

        yield return ("nested-selectors-siblings", [30, .. Enumerable.Range(0, 90).Select(i => (byte)(i % 3 == 0 ? i / 9 : i)), .. Enumerable.Range(0, 60).Select(i => (byte)(i * 7))]);
    }

    /// <summary>Reads the choices from the input: a choice is 0 at the end of the input.</summary>
    private ref struct NestedSelectorReader(ReadOnlySpan<byte> data)
    {
        private ReadOnlySpan<byte> _data = data;

        public readonly bool IsEmpty => _data.IsEmpty;

        public int Read(int count)
        {
            if (_data.IsEmpty)
                return 0;

            var result = _data[0] % count;
            _data = _data[1..];
            return result;
        }
    }

    /// <summary>A document, whose sets of elements are the bits of an integer.</summary>
    private sealed class NestedSelectorTree
    {
        private const int BodyIndex = 3;

        private static readonly string[] LocalNames = ["div", "p", "i"];

        public NestedSelectorTree(Document document, ref NestedSelectorReader reader)
        {
            // The elements of the document also match the selectors
            var head = document.Head!;
            Elements.AddRange([document.DocumentElement!, head, head.FirstElementChild!, document.Body!]);
            Parents.AddRange([-1, 0, 1, 0]);
            var count = reader.Read(NestedSelectorsMaxElements);
            for (var i = 0; i < count; i++)
            {
                var parent = BodyIndex + reader.Read(i + 1);
                var element = document.CreateElement(LocalNames[reader.Read(LocalNames.Length)]);
                if (reader.Read(2) == 1)
                {
                    element.ClassName = "a";
                }

                Elements[parent].AppendChild(element);
                Elements.Add(element);
                Parents.Add(parent);
            }
        }

        public List<Element> Elements { get; } = [];

        /// <summary>The index of the parent of each element: the children of an element are in the order of their indexes.</summary>
        public List<int> Parents { get; } = [];

        public ulong All => (1UL << Elements.Count) - 1;

        public void ToggleClass(int index) => Elements[index].ClassName = Elements[index].ClassName == "a" ? "" : "a";

        public ulong Where(Func<Element, bool> predicate) => Where(index => predicate(Elements[index]));

        public ulong Where(Func<int, bool> predicate)
        {
            var result = 0UL;
            for (var i = 0; i < Elements.Count; i++)
            {
                if (predicate(i))
                {
                    result |= 1UL << i;
                }
            }

            return result;
        }

        /// <summary>The elements that are on the right of a combinator whose left element is in a set.</summary>
        public ulong GetRelated(ulong left, char combinator)
        {
            return Where(index =>
            {
                switch (combinator)
                {
                    case '>':
                        return Parents[index] >= 0 && Contains(left, Parents[index]);

                    case ' ':
                        for (var ancestor = Parents[index]; ancestor >= 0; ancestor = Parents[ancestor])
                        {
                            if (Contains(left, ancestor))
                                return true;
                        }

                        return false;

                    default:
                        for (var sibling = index - 1; sibling > 0; sibling--)
                        {
                            if (Parents[sibling] != Parents[index])
                                continue;

                            if (Contains(left, sibling))
                                return true;

                            if (combinator == '+')
                                return false;
                        }

                        return false;
                }
            });
        }

        public static bool Contains(ulong set, int index) => (set & (1UL << index)) != 0;
    }

    private sealed class NestedSelectorList(List<NestedComplexSelector> selectors)
    {
        public static NestedSelectorList Read(ref NestedSelectorReader reader, int depth, bool allowHas, bool relative)
        {
            var count = 1 + (reader.Read(4) == 3 ? 1 : 0);
            var selectors = new List<NestedComplexSelector>();
            for (var i = 0; i < count; i++)
            {
                selectors.Add(NestedComplexSelector.Read(ref reader, depth, allowHas, relative));
            }

            return new NestedSelectorList(selectors);
        }

        public void Serialize(StringBuilder builder)
        {
            for (var i = 0; i < selectors.Count; i++)
            {
                builder.Append(i == 0 ? "" : ", ");
                selectors[i].Serialize(builder);
            }
        }

        public ulong GetMatches(NestedSelectorTree tree) => selectors.Aggregate(0UL, (result, selector) => result | selector.GetMatches(tree, tree.All));

        /// <summary>Returns the elements that match a :has() pseudo-class whose argument is the list.</summary>
        public ulong GetAnchors(NestedSelectorTree tree) => tree.Where((int index) => selectors.Exists(selector => selector.GetMatches(tree, tree.GetRelated(1UL << index, selector.RelativeCombinator)) != 0));
    }

    private sealed class NestedComplexSelector(char relativeCombinator, bool serializeRelativeCombinator, List<NestedCompoundSelector> compounds, List<char> combinators)
    {
        private static readonly char[] Combinators = [' ', '>', '~', '+'];

        public char RelativeCombinator => relativeCombinator;

        public static NestedComplexSelector Read(ref NestedSelectorReader reader, int depth, bool allowHas, bool relative)
        {
            var relativeCombinator = relative ? Combinators[reader.Read(Combinators.Length)] : ' ';
            var compounds = new List<NestedCompoundSelector>();
            var combinators = new List<char>();
            var count = reader.Read(3);
            compounds.Add(NestedCompoundSelector.Read(ref reader, depth, allowHas));
            for (var i = 0; i < count; i++)
            {
                combinators.Add(Combinators[reader.Read(Combinators.Length)]);

                // Only one compound selector has nested levels, so that the length of the selector is bounded
                compounds.Add(NestedCompoundSelector.Read(ref reader, depth: Math.Min(depth, 1), allowHas));
            }

            return new NestedComplexSelector(relativeCombinator, relative, compounds, combinators);
        }

        public void Serialize(StringBuilder builder)
        {
            if (serializeRelativeCombinator)
            {
                builder.Append(relativeCombinator).Append(' ');
            }

            for (var i = 0; i < compounds.Count; i++)
            {
                if (i > 0)
                {
                    builder.Append(' ').Append(combinators[i - 1]).Append(' ');
                }

                compounds[i].Serialize(builder);
            }
        }

        /// <summary>Returns the elements that match the selector when its first compound selector matches one of the candidates.</summary>
        public ulong GetMatches(NestedSelectorTree tree, ulong firstCandidates)
        {
            var result = firstCandidates & compounds[0].GetMatches(tree);
            for (var i = 1; i < compounds.Count; i++)
            {
                result = tree.GetRelated(result, combinators[i - 1]) & compounds[i].GetMatches(tree);
            }

            return result;
        }
    }

    private sealed class NestedCompoundSelector(string simpleSelector, string? pseudoClass, NestedSelectorList? argument)
    {
        private static readonly string[] SimpleSelectors = ["div", "p", "i", "*", ".a", "div.a", "p.a"];
        private static readonly string[] PseudoClasses = [":is(", ":where(", ":not(", ":nth-child(2n+1 of ", ":has("];

        private ulong? _matches;
        private ulong _matchesClasses;

        public static NestedCompoundSelector Read(ref NestedSelectorReader reader, int depth, bool allowHas)
        {
            // The choices of the simple selector and of the pseudo-class are the ones of a type selector at the end of the input
            var kind = depth == 0 ? 0 : reader.Read(PseudoClasses.Length + 1);
            if (kind == PseudoClasses.Length && !allowHas)
            {
                kind = 0;
            }

            var simpleSelector = SimpleSelectors[reader.Read(SimpleSelectors.Length)];
            if (kind == 0)
                return new NestedCompoundSelector(simpleSelector, pseudoClass: null, argument: null);

            var isHas = kind == PseudoClasses.Length;
            return new NestedCompoundSelector(reader.Read(2) == 0 ? "" : simpleSelector, PseudoClasses[kind - 1], NestedSelectorList.Read(ref reader, depth - 1, allowHas && !isHas, relative: isHas));
        }

        public void Serialize(StringBuilder builder)
        {
            builder.Append(simpleSelector);
            if (pseudoClass is not null)
            {
                builder.Append(pseudoClass);
                argument!.Serialize(builder);
                builder.Append(')');
            }
        }

        public ulong GetMatches(NestedSelectorTree tree)
        {
            // The set only depends on the classes: it is computed once for the anchors of a :has()
            var classes = tree.Where((Element element) => element.ClassName == "a");
            if (_matches is null || _matchesClasses != classes)
            {
                _matches = ComputeMatches(tree);
                _matchesClasses = classes;
            }

            return _matches.Value;
        }

        private ulong ComputeMatches(NestedSelectorTree tree)
        {
            var localName = simpleSelector.Split('.')[0];
            var result = tree.Where((Element element) => (localName is "" or "*" || element.LocalName == localName) && (!simpleSelector.Contains('.', StringComparison.Ordinal) || element.ClassName == "a"));
            return pseudoClass switch
            {
                null => result,
                ":not(" => result & ~argument!.GetMatches(tree),
                ":has(" => result & argument!.GetAnchors(tree),
                ":nth-child(2n+1 of " => result & GetOddMatches(tree, argument!.GetMatches(tree)),
                _ => result & argument!.GetMatches(tree),
            };
        }

        /// <summary>Returns the elements of a set that have an even number of previous siblings in the set.</summary>
        private static ulong GetOddMatches(NestedSelectorTree tree, ulong set)
            => tree.Where((int index) => NestedSelectorTree.Contains(set, index) && Enumerable.Range(0, index).Count(i => tree.Parents[i] == tree.Parents[index] && NestedSelectorTree.Contains(set, i)) % 2 == 0);
    }
}
