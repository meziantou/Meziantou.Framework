using System.Globalization;
using System.Text;
using Meziantou.Framework.Fuzzing;
using Meziantou.Framework.WebPlatform.Css.Layout;
using Meziantou.Framework.WebPlatform.Dom;

namespace Meziantou.Framework.WebPlatform.Fuzz;

/// <summary>
/// The target of the layout result cache in the block formatting contexts with floats: the result of a box is used again at the
/// same position after the same floats, or at another position below the floats before it (see <c>LayoutResultCache</c>), and of the
/// boxes kept in a patched box tree that depend on the boxes around them (<c>::first-line</c>, a block in an inline box). Each group of 2 characters of the input toggles a class of
/// an element, then lays out the document with the verification of the incremental layout
/// (<see cref="LayoutEngine.VerifyIncrementalLayout"/>: the layout is computed again without the cache and compared).
/// </summary>
public static partial class WebPlatformFuzzTargets
{
    private const int IncrementalFloatsMaxLength = 64;
    private const int IncrementalFloatsElementCount = 20;

    private const string IncrementalFloatsPage = """
        <!DOCTYPE html><style>
        body { margin: 4px } p { margin: 4px 0 } .l { float: left } .r { float: right } .c { clear: both } .k { clear: left } .w { width: 60px } .h { height: 45px } .g { font-size: 24px }
        .n { margin-top: -30px } .m { margin: 9px 5px } .b { display: flow-root } .i { display: inline-block } .o { shape-outside: circle(50%) } .x { display: none } .p { padding: 3px; border: 1px solid }
        .f::first-letter { initial-letter: 2 } .t { display: table } .v { writing-mode: vertical-rl } .a { position: absolute } .s { position: relative; top: 5px } .e { color: green } .u { columns: 2 } .d { direction: rtl }
        .y::first-line { font-size: 20px } .j { position: sticky; top: 9px; bottom: 9px } .z { height: 30px; min-height: min-content } .q { height: 50%; max-height: max-content } .ac { margin-bottom: 40px }
        .oa { shape-outside: polygon(0 0, 100% 30%, 60% 60%, 100% 100%, 0 100%); shape-margin: 6px }
        </style><body id=e0><div id=e1><p id=e2>a a a a a a a a a a a a a a a a a a a a a a</p><div id=e3>b <span id=e4>c</span> b b b b b</div></div><div id=e5 class="l w h">d</div><div id=e6><p id=e7>e e e e e e e e e e e e e e e e e e e e</p><div id=e8 class="r w">f</div>g g g g g g g g g g</div><ul id=e9><li id=e10>h h h h h h h</li><li id=e11>i</li></ul><section id=e12><p id=e13>j j j j j j j j j j j j j j</p></section><section id=e14><div id=e15><p id=e16>k k k k k k k k k k k</p></div><span id=e17>l l<div id=e18>m<i id=e19>n</i></div>o o</span></section></body>
        """;

    private static readonly string[] IncrementalFloatsClasses = ["l", "r", "c", "k", "w", "h", "g", "n", "m", "b", "i", "o", "x", "p", "f", "t", "v", "a", "s", "e", "u", "d", "y", "j", "z", "q", "ac", "oa"];

    private static string[] IncrementalFloatsTokens => [.. Enumerable.Range(0, IncrementalFloatsClasses.Length).Select(static i => ((char)('a' + i)).ToString())];

    [FuzzTarget("webplatform-incremental-floats")]
    [FuzzSeedSource(nameof(GetIncrementalFloatsSeeds))]
    [FuzzDictionary(nameof(IncrementalFloatsTokens))]
    public static void IncrementalFloats(string input)
    {
        if (input.Length > IncrementalFloatsMaxLength)
        {
            input = input[..IncrementalFloatsMaxLength];
        }

        var previousLayout = LayoutEngine.VerifyIncrementalLayout;
        LayoutEngine.VerifyIncrementalLayout = true;
        try
        {
            using var context = new BrowsingContext(new BrowsingContextOptions { TimeProvider = FrozenTimeProvider.Instance, Viewport = new ViewportOptions { Width = 200, Height = 300 } });
            var document = context.Navigate("https://example.com/", _ => IncrementalFloatsPage);
            var layoutEngine = document.GetLayoutEngine();
            layoutEngine.EnsureLayout();
            for (var i = 0; i + 1 < input.Length; i += 2)
            {
                var element = document.GetElementById("e" + Index(input[i], IncrementalFloatsElementCount).ToString(CultureInfo.InvariantCulture))!;
                element.ClassList.Toggle(IncrementalFloatsClasses[Index(input[i + 1], IncrementalFloatsClasses.Length)]);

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

    private static IEnumerable<(string Name, byte[] Data)> GetIncrementalFloatsSeeds()
    {
        (int Element, string Classes)[][] values =
        [
            // Changes that keep the floats, before, in and after them
            [(2, "e"), (5, "e"), (7, "e"), (8, "e"), (10, "e"), (13, "e")],

            // Floats that move, appear and disappear
            [(2, "g"), (13, "e"), (5, "r"), (11, "e"), (8, "x"), (13, "e"), (8, "x"), (4, "l"), (7, "e")],

            // Clearance, negative margins and margins that collapse
            [(9, "c"), (13, "e"), (12, "n"), (13, "c"), (6, "e"), (12, "k"), (6, "n"), (11, "e")],

            // Float areas, initial letters and formatting contexts next to the floats
            [(5, "o"), (13, "e"), (7, "f"), (12, "b"), (13, "e"), (9, "t"), (10, "e"), (12, "u"), (7, "e")],

            // The content below the floats moves, with its own floats
            [(4, "l"), (15, "r"), (1, "ac"), (15, "h"), (2, "h"), (1, "ac"), (12, "h"), (0, "g")],

            // The ::first-line styles of the ancestors
            [(14, "y"), (15, "y"), (13, "e"), (14, "y"), (0, "y"), (2, "x"), (12, "y"), (0, "y")],

            // A block in an inline box, and its positioned contents
            [(17, "s"), (19, "a"), (18, "e"), (17, "e"), (13, "g"), (17, "j"), (18, "l"), (17, "x"), (17, "x"), (15, "e")],

            // The clearance of a block in an inline box
            [(15, "l"), (15, "w"), (15, "h"), (18, "c"), (13, "e"), (18, "b"), (18, "c"), (17, "e"), (15, "h"), (12, "h"), (18, "m")],

            // Intrinsic minimum and maximum block sizes
            [(14, "z"), (15, "z"), (16, "q"), (6, "z"), (7, "q"), (12, "b"), (12, "q"), (15, "x")],

            // Float areas with a margin
            [(5, "oa"), (7, "e"), (8, "oa"), (13, "e"), (6, "g"), (2, "e"), (5, "r"), (8, "l"), (10, "e"), (5, "h")],
        ];
        for (var i = 0; i < values.Length; i++)
        {
            var text = new StringBuilder();
            foreach (var (element, name) in values[i])
            {
                text.Append((char)('a' + element)).Append((char)('a' + Array.IndexOf(IncrementalFloatsClasses, name)));
            }

            yield return ("incremental-floats-" + i.ToString(CultureInfo.InvariantCulture), Encoding.UTF8.GetBytes(text.ToString()));
        }
    }
}
