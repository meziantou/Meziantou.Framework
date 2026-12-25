using System.Globalization;
using System.Text;
using Meziantou.Framework.Fuzzing;
using Meziantou.Framework.WebPlatform.Css.Layout;
using Meziantou.Framework.WebPlatform.Dom;

namespace Meziantou.Framework.WebPlatform.Fuzz;

/// <summary>
/// The target of the layout result cache in the documents with anchor-positioned boxes and remembered sizes: the anchor queries find
/// the anchors in the results of the previous layouts, and the boxes that skip their contents use their last remembered size (see
/// <c>LayoutResultCache</c>). Each group of 2 characters of the input toggles a class of an element, scrolls it, or updates the
/// rendering, then lays out the document with the verification of the incremental layout (<see cref="LayoutEngine.VerifyIncrementalLayout"/>).
/// </summary>
public static partial class WebPlatformFuzzTargets
{
    private const int IncrementalAnchorsMaxLength = 48;
    private const int IncrementalAnchorsElementCount = 17;

    private const string IncrementalAnchorsPage = """
        <!DOCTYPE html><style>
        body { margin: 4px } p { margin: 4px 0 } .a { anchor-name: --a } .b { anchor-name: --b } .t { position: absolute; position-anchor: --a; top: anchor(bottom); left: anchor(right, 5px) } .u { position-area: bottom right; position-anchor: --b }
        .v { position-try-fallbacks: flip-block, flip-inline; bottom: anchor(--b top) } .w { width: 60px } .h { height: 45px } .g { font-size: 24px } .o { overflow: auto; height: 50px } .r { position: relative } .s { position: sticky; top: 3px }
        .x { display: none } .f { float: left } .d { display: flex } .m { transform: translate(5px, 7px) scale(0.5) } .i { display: inline } .e { color: green } .c { contain-intrinsic-size: auto 30px } .k { content-visibility: hidden } .p { position: fixed } .q { width: anchor-size(--a width) }
        </style><body id=e0><div id=e1><p id=e2>a a a a a a</p></div><div id=e3><div id=e4><p id=e5 class=a>b b b</p><p id=e6>c <b id=e7 class=b>d</b> c</p></div><p id=e8>e e e e e e e e e e e e e e</p></div>
        <section id=e9><div id=e10><p id=e11>f f f</p><p id=e12>g g g</p></div></section><div id=e13 class=t>h</div><div id=e14 class=u>i <i id=e15>j</i></div><p id=e16>k</p></body>
        """;

    private static readonly string[] IncrementalAnchorsClasses = ["a", "b", "t", "u", "v", "w", "h", "g", "o", "r", "s", "x", "f", "d", "m", "i", "e", "c", "k", "p", "q"];

    private static string[] IncrementalAnchorsTokens => [.. Enumerable.Range(0, 23).Select(static i => ((char)('a' + i)).ToString())];

    [FuzzTarget("webplatform-incremental-anchors")]
    [FuzzSeedSource(nameof(GetIncrementalAnchorsSeeds))]
    [FuzzDictionary(nameof(IncrementalAnchorsTokens))]
    public static void IncrementalAnchors(string input)
    {
        if (input.Length > IncrementalAnchorsMaxLength)
        {
            input = input[..IncrementalAnchorsMaxLength];
        }

        var previousLayout = LayoutEngine.VerifyIncrementalLayout;
        LayoutEngine.VerifyIncrementalLayout = true;
        try
        {
            using var context = new BrowsingContext(new BrowsingContextOptions { TimeProvider = FrozenTimeProvider.Instance, Viewport = new ViewportOptions { Width = 200, Height = 300 } });
            var document = context.Navigate("https://example.com/", _ => IncrementalAnchorsPage);
            var layoutEngine = document.GetLayoutEngine();
            layoutEngine.EnsureLayout();
            for (var i = 0; i + 1 < input.Length; i += 2)
            {
                var element = document.GetElementById("e" + Index(input[i], IncrementalAnchorsElementCount).ToString(CultureInfo.InvariantCulture))!;
                var operation = Index(input[i + 1], IncrementalAnchorsClasses.Length + 2);
                if (operation < IncrementalAnchorsClasses.Length)
                {
                    element.ClassList.Toggle(IncrementalAnchorsClasses[operation]);
                }
                else if (operation == IncrementalAnchorsClasses.Length)
                {
                    element.ScrollTop = element.ScrollTop == 0 ? 20 : 0;
                }
                else
                {
                    layoutEngine.UpdateRendering();
                }

                // (the layout is verified when it is updated)
                layoutEngine.EnsureLayout();
            }
        }
        finally
        {
            LayoutEngine.VerifyIncrementalLayout = previousLayout;
        }

        static int Index(char value, int count) => (int)((uint)(value - 'a') % (uint)count);
    }

    private static IEnumerable<(string Name, byte[] Data)> GetIncrementalAnchorsSeeds()
    {
        const string Scroll = "scroll";
        const string Render = "render";
        (int Element, string Operation)[][] values =
        [
            // The anchors move with the boxes before them
            [(2, "g"), (2, "h"), (16, "e"), (1, "x"), (8, "e"), (2, "h")],

            // The anchors in the contents of scroll containers, of sticky positioned boxes and of transformed boxes
            [(3, "o"), (3, Scroll), (2, "h"), (4, "s"), (2, "h"), (3, Scroll), (4, "m"), (2, "g"), (0, Render), (2, "e")],

            // The anchors change, and the containing blocks of the positioned boxes
            [(5, "a"), (11, "a"), (0, "r"), (12, "b"), (10, "r"), (15, "t"), (5, "a"), (11, "x"), (13, "x"), (13, "x")],

            // The position options, and a position that depends on another positioned box
            [(13, "v"), (2, "h"), (2, "g"), (14, "a"), (14, "q"), (0, Render), (8, "h"), (13, "p"), (2, "h")],

            // The remembered sizes, used when the contents are skipped
            [(9, "c"), (0, Render), (9, "k"), (11, "h"), (2, "e"), (9, "k"), (0, Render), (9, "k"), (3, "c"), (0, Render), (3, "k"), (5, "h")],
        ];
        for (var i = 0; i < values.Length; i++)
        {
            var text = new StringBuilder();
            foreach (var (element, operation) in values[i])
            {
                var index = operation switch
                {
                    Scroll => IncrementalAnchorsClasses.Length,
                    Render => IncrementalAnchorsClasses.Length + 1,
                    _ => Array.IndexOf(IncrementalAnchorsClasses, operation),
                };
                text.Append((char)('a' + element)).Append((char)('a' + index));
            }

            yield return ("incremental-anchors-" + i.ToString(CultureInfo.InvariantCulture), Encoding.UTF8.GetBytes(text.ToString()));
        }
    }
}
