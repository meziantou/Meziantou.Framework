using System.Globalization;
using System.Text;
using Meziantou.Framework.Fuzzing;
using Meziantou.Framework.WebPlatform.Css.Layout;
using Meziantou.Framework.WebPlatform.Dom;

namespace Meziantou.Framework.WebPlatform.Fuzz;

/// <summary>
/// The target of the patches of the box trees that use quotes, whose depth of nesting continues from the previous boxes in tree
/// order (see <c>BoxTree.QuoteElements</c>). Each group of 2 characters of the input toggles a class of an element, moves it, or
/// removes it, then lays out the document with the verification of the incremental layout (<see cref="LayoutEngine.VerifyIncrementalLayout"/>:
/// the patched box tree is compared with the box tree built for the document).
/// </summary>
public static partial class WebPlatformFuzzTargets
{
    private const int IncrementalQuotesMaxLength = 64;
    private const int IncrementalQuotesElementCount = 10;

    private const string IncrementalQuotesPage = """
        <!DOCTYPE html><style>
        .q::before { content: open-quote } .q::after { content: close-quote } .o::before { content: open-quote } .c::after { content: close-quote }
        .n::before { content: no-open-quote } .t::before, .t::after { display: contents } .s { contain: style } .z { container-type: inline-size }
        .h { display: none } .g { color: green } .f { display: flex } .i { display: inline } @container (width > 10px) { .w::before { content: open-quote } }
        </style><body id=e0><div id=e1><p id=e2>a <q id=e3>b</q></p><p id=e4>c</p></div><section id=e5><div id=e6><span id=e7>d</span></div><div id=e8>e</div></section><p id=e9>f <q>g</q></p>
        """;

    private static readonly string[] IncrementalQuotesClasses = ["q", "o", "c", "n", "t", "s", "z", "h", "g", "f", "i", "w"];

    private static string[] IncrementalQuotesTokens => [.. Enumerable.Range(0, 20).Select(static i => ((char)('a' + i)).ToString())];

    [FuzzTarget("webplatform-incremental-quotes")]
    [FuzzSeedSource(nameof(GetIncrementalQuotesSeeds))]
    [FuzzDictionary(nameof(IncrementalQuotesTokens))]
    public static void IncrementalQuotes(string input)
    {
        if (input.Length > IncrementalQuotesMaxLength)
        {
            input = input[..IncrementalQuotesMaxLength];
        }

        var previousLayout = LayoutEngine.VerifyIncrementalLayout;
        LayoutEngine.VerifyIncrementalLayout = true;
        try
        {
            using var context = new BrowsingContext(new BrowsingContextOptions { TimeProvider = FrozenTimeProvider.Instance, Viewport = new ViewportOptions { Width = 400, Height = 300 } });
            var document = context.Navigate("https://example.com/", _ => IncrementalQuotesPage);
            var elements = Enumerable.Range(0, IncrementalQuotesElementCount).Select(i => document.GetElementById("e" + i.ToString(CultureInfo.InvariantCulture))!).ToArray();
            var layoutEngine = document.GetLayoutEngine();
            layoutEngine.EnsureLayout();
            for (var i = 0; i + 1 < input.Length; i += 2)
            {
                var element = elements[Index(input[i], elements.Length)];
                var operation = Index(input[i + 1], IncrementalQuotesClasses.Length + elements.Length + 1);
                if (operation < IncrementalQuotesClasses.Length)
                {
                    element.ClassList.Toggle(IncrementalQuotesClasses[operation]);
                }
                else if (operation == IncrementalQuotesClasses.Length + elements.Length)
                {
                    // (the body element stays in the document)
                    if (!ReferenceEquals(element, elements[0]))
                    {
                        element.Remove();
                    }
                }
                else if (elements[operation - IncrementalQuotesClasses.Length] is var parent && !element.Contains(parent))
                {
                    parent.InsertBefore(element, element.ParentNode == parent ? parent.FirstChild : null);
                }

                // (the layout and the box tree are verified when they are updated)
                layoutEngine.EnsureLayout();
            }
        }
        finally
        {
            LayoutEngine.VerifyIncrementalLayout = previousLayout;
        }

        static int Index(char value, int count) => (int)((uint)(value - 'a') % (uint)count);
    }

    private static IEnumerable<(string Name, byte[] Data)> GetIncrementalQuotesSeeds()
    {
        // (element, operation) as indexes: the classes, then the new parents (12 to 21), then the removal (22)
        (int Element, int Operation)[][] values =
        [
            // Changes of the elements without quotes
            [(4, 8), (8, 8), (6, 9), (7, 8), (4, 8)],

            // Elements that start and stop using quotes, with and without boxes
            [(4, 1), (8, 8), (4, 1), (6, 3), (6, 4), (8, 2), (6, 3), (8, 8)],

            // Moves, removals and hidden elements
            [(3, 16), (4, 13), (2, 17), (3, 22), (4, 8), (2, 7), (2, 7), (3, 18)],

            // Size containers, and style containment
            [(5, 1), (6, 6), (7, 11), (8, 8), (4, 8), (5, 5), (7, 8)],
        ];
        for (var i = 0; i < values.Length; i++)
        {
            var text = new StringBuilder();
            foreach (var (element, operation) in values[i])
            {
                text.Append((char)('a' + element)).Append((char)('a' + operation));
            }

            yield return ("incremental-quotes-" + i.ToString(CultureInfo.InvariantCulture), Encoding.UTF8.GetBytes(text.ToString()));
        }
    }
}
