using System.Globalization;
using System.Text;
using Meziantou.Framework.Fuzzing;
using Meziantou.Framework.WebPlatform.Css.Layout;
using Meziantou.Framework.WebPlatform.Dom;

namespace Meziantou.Framework.WebPlatform.Fuzz;

/// <summary>
/// The target of the inline boxes and of the fieldsets that keep their boxes and their layouts when their style only places them
/// (see <c>BoxTreeBuilder.TryRestyle</c>, <c>LayoutResultCache.SetPlacedInlineBoxStyle</c>): the fragments of an inline box are moved in
/// the lines of its block container. Each group of 2 characters of the input toggles a class of an element of a page, then lays out the
/// document with the verification of the incremental layout (<see cref="LayoutEngine.VerifyIncrementalLayout"/>), and at the end the
/// layout and the display list are compared with the ones of a new document parsed from the serialization of the document.
/// </summary>
public static partial class WebPlatformFuzzTargets
{
    private const int IncrementalPlacementMaxLength = 128;

    // (the first classes are the ones that place a box)
    private const string IncrementalPlacementStyleSheet = """
        body { margin: 4px } p { margin: 4px 0 } #e4, #e6, #e7, #e10, #e13 { position: relative }
        .a { left: 7px } .b { left: 0.1px; top: -3.3px } .c { left: 5%; bottom: 10% } .d { left: 390px } .e { right: 4px; top: 280px } .f { opacity: .5 } .g { z-index: 1 } .h { transform: translate(4px, 2px) }
        .i { position: relative } .j { position: static !important } .k { position: sticky !important; top: 5px } .l { position: absolute !important } .m { float: left }
        .n { display: inline-block } .o { overflow: auto; height: 34px } .p { padding: 2px; border: 1px solid } .q { overflow: hidden; white-space: nowrap; text-overflow: ellipsis; width: 90px }
        .r { direction: rtl } .s { writing-mode: vertical-rl; height: 90px } .t { writing-mode: vertical-lr; height: 90px } .u { display: grid } .v { display: contents }
        .w { line-clamp: 2; width: 100px } .x { columns: 2; width: 200px } .y::first-line { font-size: 20px } .z { text-align: justify; width: 110px } .A { position: fixed !important }
        """;

    private const string IncrementalPlacementBody = "<div id=e1>some text <b id=e2>bold <span id=e3>text <i id=e4>a b c <u id=e5>d <img width=10 height=20> e</u> f</i> \u05d0\u05d1</span> text</b> end</div><fieldset id=e6><legend id=e7>legend</legend>text <span id=e8>word <ruby id=e9>ab<rt id=e10>annotation</rt></ruby></span><p id=e11>a a <a id=e12>b b</a></p></fieldset><fieldset id=e13><p id=e14>c</p><div id=e15>d</div></fieldset>";

    private const int IncrementalPlacementElementCount = 16;

    private const string IncrementalPlacementClasses = "abcdefghijklmnopqrstuvwxyzA";

    private static string[] IncrementalPlacementTokens => [.. Enumerable.Range(0, IncrementalPlacementClasses.Length).Select(static i => ((char)('a' + i)).ToString())];

    [FuzzTarget("webplatform-incremental-placement")]
    [FuzzSeedSource(nameof(GetIncrementalPlacementSeeds))]
    [FuzzDictionary(nameof(IncrementalPlacementTokens))]
    public static void IncrementalPlacement(string input)
    {
        if (input.Length > IncrementalPlacementMaxLength)
        {
            input = input[..IncrementalPlacementMaxLength];
        }

        var previousLayout = LayoutEngine.VerifyIncrementalLayout;
        LayoutEngine.VerifyIncrementalLayout = true;
        try
        {
            using var context = new BrowsingContext(new BrowsingContextOptions { TimeProvider = FrozenTimeProvider.Instance, Viewport = new ViewportOptions { Width = 400, Height = 300 } });
            var document = context.Navigate("https://example.com/", _ => "<!DOCTYPE html><style>" + IncrementalPlacementStyleSheet + "</style><body id=e0>" + IncrementalPlacementBody);
            document.GetLayoutEngine().EnsureLayout();
            for (var i = 0; i + 1 < input.Length; i += 2)
            {
                var element = document.GetElementById("e" + Index(input[i], IncrementalPlacementElementCount).ToString(CultureInfo.InvariantCulture))!;
                element.ClassList.Toggle(IncrementalPlacementClasses[Index(input[i + 1], IncrementalPlacementClasses.Length)].ToString());

                // (the layout is verified when it is updated)
                document.GetLayoutEngine().EnsureLayout();
            }

            // The layout and the painting are the ones of a new document
            using var expectedContext = new BrowsingContext(new BrowsingContextOptions { TimeProvider = FrozenTimeProvider.Instance, Viewport = new ViewportOptions { Width = 400, Height = 300 } });
            var expected = expectedContext.Navigate("https://example.com/", _ => "<!DOCTYPE html>" + document.DocumentElement!.OuterHtml);
            FuzzAssert.Equal(expected.GetLayoutEngine().Dump(), document.GetLayoutEngine().Dump(), "The layout is not the layout of a new document");
            FuzzAssert.Equal(expected.GetLayoutEngine().GetDisplayList(wholeDocument: true)!.Dump(), document.GetLayoutEngine().GetDisplayList(wholeDocument: true)!.Dump(), "The painting is not the painting of a new document");
        }
        finally
        {
            LayoutEngine.VerifyIncrementalLayout = previousLayout;
        }

        static int Index(char value, int count) => (int)((uint)(value - 'a') % (uint)count);
    }

    private static IEnumerable<(string Name, byte[] Data)> GetIncrementalPlacementSeeds()
    {
        // (element, class) as indexes
        (int Element, int Class)[][] values =
        [
            // Nested inline boxes that move, in one line then in several lines
            [(4, 0), (4, 1), (2, 8), (2, 0), (4, 5), (3, 8), (3, 6), (1, 25), (4, 1), (2, 1), (4, 0), (5, 8), (5, 4)],

            // Percentages, positions that change, and a scrollbar of the viewport
            [(4, 2), (4, 0), (4, 9), (4, 0), (4, 9), (4, 3), (4, 3), (4, 4), (4, 10), (4, 0), (4, 11), (4, 0)],

            // Floats, absolutely positioned boxes and atomic inlines in an inline box that moves
            [(5, 12), (4, 0), (4, 1), (5, 12), (5, 11), (4, 0), (4, 6), (5, 11), (5, 13), (4, 0), (4, 7), (5, 13), (5, 26), (4, 0), (4, 1), (3, 8), (3, 4)],

            // Block containers whose lines or scrollbars depend on their contents
            [(1, 14), (4, 3), (4, 4), (1, 14), (1, 16), (4, 0), (1, 16), (1, 22), (4, 0), (4, 1), (1, 22), (1, 23), (4, 0), (1, 23), (1, 24), (4, 0)],

            // Writing modes
            [(1, 17), (4, 0), (4, 4), (1, 18), (4, 1), (4, 0), (1, 18), (1, 19), (4, 0), (4, 4), (4, 1)],

            // Fieldsets: insets, transforms (the containing block of the positioned descendants), a content box that scrolls or is a grid
            [(6, 0), (6, 1), (6, 7), (11, 11), (6, 7), (6, 5), (13, 20), (13, 0), (13, 14), (13, 1), (13, 7), (6, 11), (6, 0), (7, 0), (6, 24), (6, 0)],

            // An inline box with a ruby annotation in a fieldset
            [(8, 8), (8, 0), (10, 0), (9, 8), (9, 1), (6, 0), (8, 3), (12, 8), (12, 0), (11, 24), (12, 1)],
        ];
        for (var i = 0; i < values.Length; i++)
        {
            var text = new StringBuilder();
            foreach (var (element, @class) in values[i])
            {
                text.Append((char)('a' + element)).Append((char)('a' + @class));
            }

            yield return ("incremental-placement-" + i.ToString(CultureInfo.InvariantCulture), Encoding.UTF8.GetBytes(text.ToString()));
        }
    }
}
