using System.Globalization;
using System.Text;
using Meziantou.Framework.Fuzzing;
using Meziantou.Framework.WebPlatform.Css.Layout;
using Meziantou.Framework.WebPlatform.Dom;

namespace Meziantou.Framework.WebPlatform.Fuzz;

/// <summary>
/// The target of the layout result cache in the pages laid out by a grid or a flex container, which lay out their items more
/// than once per pass (to measure them, then in their grid areas or flex lines): the layout of a box can return the fragment of
/// a previous layout of the same pass (see <c>LayoutResultCache.CanReuseInPass</c>), also when the block size of its containing
/// block, which its layout does not use, changed (see <c>LayoutResultCache.IsSameSpace</c>), and the box of an element whose style
/// only places it is kept with its layout (see <c>LayoutResultCache.SetPlacedBoxStyle</c>). Each group of 2 characters of the input
/// toggles a class of an element of a page, then lays out the document with the verification of the incremental layout
/// (<see cref="LayoutEngine.VerifyIncrementalLayout"/>: the layout is computed again without the cache and compared), and at the
/// end the layout is compared with the one of a new document parsed from the serialization of the document.
/// </summary>
public static partial class WebPlatformFuzzTargets
{
    private const int IncrementalPageLayoutMaxLength = 128;

    // (the size container has a fixed width: its size is the same in each of its layouts in a pass, see LayoutResultCache)
    private const string IncrementalPageLayoutStyleSheet = """
        body { margin: 4px } p { margin: 4px 0 } .g { display: grid; grid-template-columns: 1fr 80px; gap: 4px } .f { display: flex; gap: 4px }
        .c { flex-direction: column } .x { flex: 1; min-width: 0 } .w { width: 50% } .b { font-size: 24px } .m { margin: 6px 3px }
        .n { display: none } .s { align-self: start; justify-self: start } .h { height: 60px } .i { display: inline-block } .p { padding: 5px 2px }
        .q { container-type: inline-size; width: 120px; flex: none; justify-self: start } @container (width < 150px) { .b { color: green; padding-left: 7px } }
        .t { height: 50% } .u { min-height: 80%; max-height: calc(100% + 9px) } .v { writing-mode: vertical-rl } .r { position: relative; top: 10% } .d { display: table } .o { overflow: auto; height: stretch }
        .z { display: grid; grid-column: 1 / -1; grid-template-columns: subgrid } .a { position: absolute; bottom: 10%; grid-column: 2 }
        .j { position: relative; left: 7px; z-index: 1 } .k { left: 5%; right: 4px; opacity: .5 } .l { transform: translate(4px, 2px) } .e { position: absolute; left: 30px } .y { position: fixed; top: 6px }
        .tt { text-box: trim-both cap alphabetic } .sc { overflow: auto; height: 34px } .sm { max-height: 21px }
        """;

    private const string IncrementalPageLayoutBody = "<header id=e1>head</header><main id=e2 class=x><section id=e3><p id=e4>a a a</p><p id=e5>b <span id=e6>c</span></p><div id=e7><p>d</p><ul><li>x<li>y</ul></div></section></main><aside id=e8><p id=e9>side text</p></aside>";

    private const int IncrementalPageLayoutElementCount = 10;

    // (the classes after the ones of the letters are the next characters: the other characters keep their class in the inputs of the regressions)
    private const int IncrementalPageLayoutLetterCount = 26;

    private static readonly string[] IncrementalPageLayoutClasses = ["g", "f", "c", "x", "w", "b", "m", "n", "s", "h", "i", "p", "q", "t", "u", "v", "r", "d", "o", "z", "a", "j", "k", "l", "e", "y", "tt", "sc", "sm"];

    private static string[] IncrementalPageLayoutTokens => [.. Enumerable.Range(0, IncrementalPageLayoutClasses.Length).Select(static i => ((char)('a' + i)).ToString())];

    [FuzzTarget("webplatform-incremental-page-layout")]
    [FuzzSeedSource(nameof(GetIncrementalPageLayoutSeeds))]
    [FuzzDictionary(nameof(IncrementalPageLayoutTokens))]
    public static void IncrementalPageLayout(string input)
    {
        if (input.Length > IncrementalPageLayoutMaxLength)
        {
            input = input[..IncrementalPageLayoutMaxLength];
        }

        var previousLayout = LayoutEngine.VerifyIncrementalLayout;
        LayoutEngine.VerifyIncrementalLayout = true;
        try
        {
            using var context = new BrowsingContext(new BrowsingContextOptions { TimeProvider = FrozenTimeProvider.Instance, Viewport = new ViewportOptions { Width = 400, Height = 300 } });
            var document = context.Navigate("https://example.com/", _ => "<!DOCTYPE html><style>" + IncrementalPageLayoutStyleSheet + "</style><body id=e0 class=g>" + IncrementalPageLayoutBody);
            var layoutEngine = document.GetLayoutEngine();
            layoutEngine.EnsureLayout();
            for (var i = 0; i + 1 < input.Length; i += 2)
            {
                var element = document.GetElementById("e" + Index(input[i], IncrementalPageLayoutElementCount).ToString(CultureInfo.InvariantCulture))!;
                element.ClassList.Toggle(IncrementalPageLayoutClasses[input[i + 1] - 'a' is var index && index >= 0 && index < IncrementalPageLayoutClasses.Length ? index : Index(input[i + 1], IncrementalPageLayoutLetterCount)]);

                // (the layout is verified when it is updated)
                layoutEngine.EnsureLayout();
            }

            // The layout is the one of a new document
            using var expectedContext = new BrowsingContext(new BrowsingContextOptions { TimeProvider = FrozenTimeProvider.Instance, Viewport = new ViewportOptions { Width = 400, Height = 300 } });
            var expected = expectedContext.Navigate("https://example.com/", _ => "<!DOCTYPE html>" + document.DocumentElement!.OuterHtml);
            FuzzAssert.Equal(expected.GetLayoutEngine().Dump(), layoutEngine.Dump(), "The layout is not the layout of a new document");
        }
        finally
        {
            LayoutEngine.VerifyIncrementalLayout = previousLayout;
        }

        static int Index(char value, int count) => (int)((uint)(value - 'a') % (uint)count);
    }

    private static IEnumerable<(string Name, byte[] Data)> GetIncrementalPageLayoutSeeds()
    {
        // (element, class) as indexes: e0 is the body (a grid), e2 the main column, e3 its section, e8 the sidebar
        (int Element, int Class)[][] values =
        [
            // A grid page: the contents of the items are measured for the rows, then laid out in their grid areas
            [(4, 5), (5, 6), (4, 5), (9, 5), (7, 4), (6, 10)],

            // A flex page (the body becomes a flex container), then a column flex container
            [(0, 0), (0, 1), (4, 5), (9, 11), (2, 3), (0, 2), (5, 6), (8, 9), (3, 8)],

            // A size container in the main column of the grid, then of the flex page
            [(3, 12), (4, 5), (3, 5), (9, 5), (0, 0), (0, 1), (5, 5), (3, 12)],

            // Items that are not stretched, hidden, inline-blocks, sized by a percentage
            [(2, 8), (4, 5), (8, 7), (4, 5), (8, 7), (7, 10), (3, 4), (5, 9), (2, 8)],

            // Contents whose layout uses the block size of their containing block: percentages, a vertical writing mode, stretch
            [(4, 13), (5, 14), (7, 15), (4, 16), (9, 5), (4, 13), (3, 1), (5, 18), (9, 5)],

            // Tables, nested grids and subgrids, whose boxes are laid out by both a measure and their final layout
            [(6, 17), (3, 0), (9, 5), (7, 19), (2, 0), (9, 5), (7, 20), (5, 17), (4, 5), (8, 9)],

            // Boxes that only move: insets, transforms (the containing blocks of the positioned descendants) and shrink-to-fit widths
            [(3, 21), (3, 22), (3, 23), (6, 24), (3, 23), (3, 22), (7, 25), (2, 23), (7, 22), (2, 23), (8, 24), (8, 22), (9, 5), (8, 22)],

            // The first and the last formatted lines trimmed by an ancestor, in boxes that do not change
            [(3, 26), (7, 7), (5, 7), (4, 7), (5, 7), (4, 7), (7, 7), (2, 26), (3, 26), (3, 11), (3, 11)],

            // A vertical writing mode in a scroll container that is not its parent, whose size changes
            [(4, 15), (2, 27), (2, 28), (2, 28), (8, 27), (9, 15), (8, 28), (8, 27)],
        ];
        for (var i = 0; i < values.Length; i++)
        {
            var text = new StringBuilder();
            foreach (var (element, @class) in values[i])
            {
                text.Append((char)('a' + element)).Append((char)('a' + @class));
            }

            yield return ("incremental-page-layout-" + i.ToString(CultureInfo.InvariantCulture), Encoding.UTF8.GetBytes(text.ToString()));
        }
    }
}
