using System.Globalization;
using System.Text;
using Meziantou.Framework.Fuzzing;
using Meziantou.Framework.WebPlatform.Css.Cascade;
using Meziantou.Framework.WebPlatform.Dom;

namespace Meziantou.Framework.WebPlatform.Fuzz;

/// <summary>
/// The target of the invalidation of the styles for the selectors with <c>:has()</c>, the positions of the elements and the sibling
/// combinators, when elements and texts are inserted, moved and removed (see <c>StyleInvalidationFeatures.GetHasScope</c> and
/// <c>GetSiblingsScope</c>). The first character of the input selects the rules; each group
/// of 2 characters changes an element, and the styles are updated with their verification
/// (<see cref="StyleEngine.VerifyInvalidations"/>) after some of the changes: the other ones are updated together.
/// </summary>
public static partial class WebPlatformFuzzTargets
{
    private const int HasInvalidationMaxLength = 61;
    private const int HasInvalidationElementCount = 10;
    private const int HasInvalidationOperationCount = 4 + HasInvalidationElementCount + 3;

    // (a descendant combinator after :has() affects all the elements: no other rule may hide a missing invalidation)
    private static readonly string[] HasInvalidationRules =
    [
        ".a:has(.b) .c { color: green }",
        ".a:has(> .b .c) { color: green } .c:has(.a) { width: 1px }",
        ".a:has(span) .c { color: green } .b:has(#e3) p { width: 1px }",
        ".a:has([title]) .c { color: green }",
        ".a:has(+ .b) .c { color: green } .a:has(~ .c) { width: 1px }",
        ".a:has(.b + .c) p { color: green }",
        ".a:has(.b:empty) .c { color: green } .c:has(:empty) { width: 1px }",
        ".a:has(:not(.b)) .c { color: green } .b:not(:has(.c)) { width: 1px }",
        ".a:has(.b:last-child, p.c) .c { color: green }",
        ".a:has(:is(.b, .c) > .a) p { color: green } :has(> .b) > .a { width: 1px }",
        ".a:has(.b:not(.c .b)) .c { color: green } .a:has(:nth-child(2 of .b)) { width: 1px }",
        ".a { &:has(.b) .c { color: green } .b:has(&) { width: 1px } }",
        ".a:has(+ .b) { color: green }",
        ".a:has(~ .c .b) { color: green } .b:has(+ * > .c) p { width: 1px }",
        ".a:has(.b ~ p) .c { color: green }",
        ".a:has(.b + .c > .a) { color: green } .c:has(.b:not(.a + .b)) { width: 1px }",
        ".a:has(p:only-child) .c { color: green } .b:has(> :nth-child(2)) { width: 1px }",
        ".a:first-child .c { color: green } .b:not(:last-child) { width: 1px }",
        ".a:nth-last-child(2 of .c) p { color: green } p:is(.b, :first-of-type) { width: 1px }",
        ".b + .a p { color: green } div:not(.a + div) { width: 1px }",
        ".b ~ p .c { color: green } :not([title]) + #e5 { width: 1px }",
        ".a { &:first-child .c { color: green } .b + & { width: 1px } }",
        ".a:not(.b ~ .c .a) { color: green } * + [title] { width: 1px }",
        ".c::before { content: 'x' } .a:first-child::before { content: 'y' } .a:has(+ .b)::after { content: 'z' }",
        ".a > :first-child .c { color: green } .b > * + :not(.c) { width: 1px }",
        ".a > :not(:nth-child(2)) { color: green } .b ~ * > :is(:last-child, p + *) { width: 1px }",
    ];

    private static string[] HasInvalidationTokens => [.. Enumerable.Range(0, 26).Select(static i => ((char)('a' + i)).ToString())];

    [FuzzTarget("webplatform-has-invalidation")]
    [FuzzSeedSource(nameof(GetHasInvalidationSeeds))]
    [FuzzDictionary(nameof(HasInvalidationTokens))]
    public static void HasInvalidation(string input)
    {
        if (input.Length == 0)
            return;

        if (input.Length > HasInvalidationMaxLength)
        {
            input = input[..HasInvalidationMaxLength];
        }

        var previousVerify = StyleEngine.VerifyInvalidations;
        StyleEngine.VerifyInvalidations = true;
        try
        {
            using var context = new BrowsingContext(new BrowsingContextOptions { TimeProvider = FrozenTimeProvider.Instance });
            var rules = HasInvalidationRules[Index(input[0], HasInvalidationRules.Length)];
            var document = context.Navigate("https://example.com/", _ => $"<!DOCTYPE html><style>{rules}</style><body id=e0><div id=e1 class=a><p id=e2>x</p><div id=e3><span id=e4></span><p id=e5 class=c>y</p></div></div><section id=e6><div id=e7><span id=e8 class=b></span></div><p id=e9 class=c></p></section></body>");
            var elements = Enumerable.Range(0, HasInvalidationElementCount).Select(i => document.GetElementById("e" + i.ToString(CultureInfo.InvariantCulture))!).ToArray();
            UpdateStyles();
            for (var i = 1; i + 1 < input.Length; i += 2)
            {
                var element = elements[Index(input[i], elements.Length)];
                var operation = Index(input[i + 1], HasInvalidationOperationCount * 2);
                Change(element, operation % HasInvalidationOperationCount);
                if (operation < HasInvalidationOperationCount)
                {
                    UpdateStyles();
                }
            }

            UpdateStyles();

            void Change(Element element, int operation)
            {
                switch (operation)
                {
                    case < 3:
                        element.ClassList.Toggle(((char)('a' + operation)).ToString());
                        break;

                    case 3:
                        element.ToggleAttribute("title");
                        break;

                    case < 4 + HasInvalidationElementCount:
                        if (elements[operation - 4] is var parent && !element.Contains(parent))
                        {
                            parent.InsertBefore(element, element.ParentNode == parent ? parent.FirstChild : null);
                        }

                        break;

                    // (the body element stays in the document)
                    case 4 + HasInvalidationElementCount when !ReferenceEquals(element, elements[0]):
                        element.Remove();
                        break;

                    case 5 + HasInvalidationElementCount when element.FirstChild is null:
                        element.Append(document.CreateTextNode("z"));
                        break;

                    case 6 + HasInvalidationElementCount when element.FirstChild is Text text:
                        text.Remove();
                        break;
                }
            }

            void UpdateStyles()
            {
                // (the elements that are not connected have no style)
                var engine = document.GetStyleEngine();
                foreach (var element in elements)
                {
                    if (element.IsConnected)
                    {
                        _ = engine.GetStyle(element);
                    }
                }
            }
        }
        finally
        {
            StyleEngine.VerifyInvalidations = previousVerify;
        }

        static int Index(char value, int count) => (int)((uint)(value - 'a') % (uint)count);
    }

    private static IEnumerable<(string Name, byte[] Data)> GetHasInvalidationSeeds()
    {
        // (element, operation): the classes and the title (0 to 3), the new parents (4 to 13), the removal (14), the texts (15 and
        // 16); the styles are not updated after the operations from 17
        (int Element, int Operation)[] operations = [(8, 6), (4, 1), (4, 18), (3, 31), (3, 5), (7, 24), (8, 14), (5, 16), (5, 15), (2, 3), (2, 14), (9, 5), (9, 23)];
        for (var i = 0; i < HasInvalidationRules.Length; i++)
        {
            var text = new StringBuilder();
            text.Append((char)('a' + i));
            foreach (var (element, operation) in operations)
            {
                text.Append((char)('a' + element)).Append((char)('a' + operation));
            }

            yield return ("has-invalidation-" + i.ToString(CultureInfo.InvariantCulture), Encoding.UTF8.GetBytes(text.ToString()));
        }
    }
}
