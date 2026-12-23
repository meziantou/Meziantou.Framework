using System.Globalization;
using System.Text;
using Meziantou.Framework.Fuzzing;
using Meziantou.Framework.WebPlatform.Css.Layout;
using Meziantou.Framework.WebPlatform.Dom;
using Meziantou.Framework.WebPlatform.Rendering;

namespace Meziantou.Framework.WebPlatform.Fuzz;

/// <summary>
/// The target of the MathML layout: the input is decoded to a tree of MathML elements with their attributes, the width of the
/// container, the direction and the font. The positions, the sizes and the painted items are finite, the absolutely positioned
/// contents of the token elements have one box, also once their contents changed, and the layout is the same when it is computed again.
/// </summary>
public static partial class WebPlatformFuzzTargets
{
    private const int MathMaxElements = 60;
    private const int MathMaxDepth = 12;

    private static readonly string[] MathContainers =
    [
        "mrow", "mfrac", "msqrt", "mroot", "msub", "msup", "msubsup", "munder", "mover", "munderover", "mmultiscripts", "mpadded",
        "menclose", "mstyle", "mtable", "mtr", "mtd",
    ];

    private static readonly string[] MathTokens =
    [
        "<mi>x</mi>", "<mi>i</mi>", "<mn>12</mn>", "<mo>+</mo>", "<mo>(</mo>", "<mo>|</mo>", "<mo>,</mo>", "<mo>\u2211</mo>", "<mo>\u222B</mo>", "<mo>\u2192</mo>", "<mo>^</mo>", "<mo>\u2032</mo>", "<mtext>a b</mtext>", "<mprescripts/>",
        "<mtext>a<div class=p>b</div></mtext>", "<mo><div>a</div><div class=p>b</div></mo>", "<mi><span class=p><math><mn><div class=p>1</div></mn></math></span></mi>",
    ];

    private static readonly string[] MathAttributes =
    [
        "", "accent='true'", "accentunder='true'", "displaystyle='true'", "scriptlevel='+1'", "notation='box'", "notation='longdiv circle'",
        "notation='phasorangle roundedbox'", "notation='updiagonalstrike northeastsouthwestarrow'", "columnalign='left right'", "columnalign='center'",
        "rowalign='top bottom'", "rowalign='center axis'", "align='top'", "align='bottom -1'", "align='axis 2'", "columnspan='2'", "rowspan='2'",
        "linethickness='5px'", "dir='rtl'",
    ];

    private static readonly string[] MathOperatorAttributes = ["", "linebreak='newline'", "linebreak='nobreak'", "linebreakstyle='after'", "stretchy='true'", "largeop='true'", "form='infix'", "maxsize='99999999em'", "minsize='999999em'"];

    private static readonly string[] MathFonts = ["math", "Arimo", "Ahem", "Tinos"];

    /// <summary>The tokens of the target: an operator and its attribute, a space and its sizes, a container and its attribute.</summary>
    private static string[] MathLayoutTokens => ["\u0001\u0003\u0001", "\u0002\u0040\u0010\u0001", "\u0000\u000c\u0006", "\u0000\u000e\u0009\u0000\u000f\u0000\u0000\u0010\u0000", "\u0003"];

    /// <summary>Decodes the input to a formula, and checks its layout.</summary>
    [FuzzTarget("webplatform-math-layout")]
    [FuzzSeedSource(nameof(GetMathLayoutSeeds))]
    [FuzzDictionary(nameof(MathLayoutTokens))]
    public static void MathLayout(ReadOnlySpan<byte> data)
    {
        var position = 0;
        byte Next(ReadOnlySpan<byte> input) => position < input.Length ? input[position++] : (byte)0;

        var flags = Next(data);
        var width = Next(data) * 2;
        var html = new StringBuilder();
        html.Append(CultureInfo.InvariantCulture, $"<!DOCTYPE html><style>.p {{ position: absolute }}</style><div style='width: {width}px'><math style='font-family: {MathFonts[(flags >> 4) % MathFonts.Length]}'{((flags & 1) != 0 ? " display='block'" : "")}{((flags & 2) != 0 ? " overflow='linebreak'" : "")}{((flags & 4) != 0 ? " dir='rtl'" : "")}>");
        var open = new Stack<string>();
        for (var count = 0; position < data.Length && count < MathMaxElements; count++)
        {
            switch (Next(data) % 4)
            {
                case 0 when open.Count < MathMaxDepth:
                    var name = MathContainers[Next(data) % MathContainers.Length];
                    html.Append(CultureInfo.InvariantCulture, $"<{name} {MathAttributes[Next(data) % MathAttributes.Length]}>");
                    open.Push(name);
                    break;

                case 1:
                    var token = MathTokens[Next(data) % MathTokens.Length];
                    var attribute = MathOperatorAttributes[Next(data) % MathOperatorAttributes.Length];
                    html.Append(token.StartsWith("<mo>", StringComparison.Ordinal) ? "<mo " + attribute + token[3..] : token);
                    break;

                case 2:
                    html.Append(CultureInfo.InvariantCulture, $"<mspace width='{Next(data)}px' height='{Next(data)}px'{(Next(data) % 4 == 1 ? " linebreak='newline'" : "")}></mspace>");
                    break;

                default:
                    if (open.TryPop(out var closed))
                    {
                        html.Append(CultureInfo.InvariantCulture, $"</{closed}>");
                    }

                    break;
            }
        }

        while (open.TryPop(out var remaining))
        {
            html.Append(CultureInfo.InvariantCulture, $"</{remaining}>");
        }

        html.Append("</math></div>");

        using var context = new BrowsingContext(new BrowsingContextOptions { TimeProvider = FrozenTimeProvider.Instance });
        var document = context.Navigate("https://example.com/", _ => html.ToString());
        var elements = document.QuerySelectorAll("math, math *").Cast<Element>().ToArray();
        var container = (HtmlElement)document.QuerySelector("div")!;
        var rects = GetRects();
        foreach (var rect in rects)
        {
            FuzzAssert.True(rect is not { } value || (double.IsFinite(value.X) && double.IsFinite(value.Y) && double.IsFinite(value.Width) && double.IsFinite(value.Height)), "the box of an element is finite");
        }

        foreach (var item in document.GetLayoutEngine().GetDisplayList(wholeDocument: true)!.Items)
        {
            var isFinite = item switch
            {
                DrawRectItem { Rect: var rect } => double.IsFinite(rect.X) && double.IsFinite(rect.Y) && double.IsFinite(rect.Width) && double.IsFinite(rect.Height),
                DrawPathItem { Path: var path } => path.Points.All(point => double.IsFinite(point.X) && double.IsFinite(point.Y)),
                DrawGlyphsItem { Run: var run } => run.Positions.All(point => double.IsFinite(point.X) && double.IsFinite(point.Y)),
                _ => true,
            };
            FuzzAssert.True(isFinite, "a painted item is finite");
        }

        // (the contents of the positioned elements change, then are restored)
        var positioned = document.QuerySelectorAll(".p").Cast<Element>().ToArray();
        CheckPositionedElements();
        foreach (var element in positioned)
        {
            element.AppendChild(document.CreateElement("br"));
            CheckPositionedElements();
        }

        foreach (var element in positioned)
        {
            element.RemoveChild(element.LastChild!);
        }

        // The layout does not depend on the previous layouts
        container.SetAttribute("style", "width: 1px");
        _ = GetRects();
        container.SetAttribute("style", string.Create(CultureInfo.InvariantCulture, $"width: {width}px"));
        var again = GetRects();
        for (var i = 0; i < rects.Length; i++)
        {
            FuzzAssert.Equal(rects[i], again[i], $"the box of <{elements[i].LocalName}> of the layout computed again");
        }

        void CheckPositionedElements()
        {
            foreach (var element in positioned)
            {
                FuzzAssert.True(element.GetClientRects().Length <= 1, $"an absolutely positioned element has several boxes: {html}");
            }
        }

        PhysicalRect?[] GetRects() => [.. elements.Select(element => document.GetLayoutEngine().GetBorderBoxRect(element))];
    }

    /// <summary>The seeds: the scenarios of the unit tests (an enclosure, an accent, a stretched operator, the broken lines, a table).</summary>
    private static IEnumerable<(string Name, byte[] Data)> GetMathLayoutSeeds()
    {
        byte[][] scenarios =
        [
            // menclose, with the notations
            [0, 200, 0, 12, 5, 2, 40, 20, 0, 3, 0, 12, 6, 2, 40, 20, 0, 3, 0, 12, 7, 2, 40, 20, 0, 3, 0, 12, 8, 1, 2, 0],

            // An accent over an i and over a tall base, scripts
            [0, 200, 0, 8, 1, 1, 1, 0, 1, 10, 0, 3, 0, 8, 1, 2, 10, 60, 0, 1, 10, 0, 3, 0, 5, 0, 1, 0, 0, 1, 11, 0],

            // Stretched operators with the Unicode assemblies, a huge minsize, a radical in right-to-left math
            [0x10, 200, 2, 1, 100, 0, 1, 5, 4, 1, 5, 8, 1, 5, 7],
            [0x14, 200, 0, 2, 0, 2, 20, 20, 0],

            // A large operator with scripts
            [1, 200, 0, 6, 3, 1, 8, 5, 2, 50, 10, 0, 2, 5, 5, 0],

            // Automatic and forced line breaks
            [3, 50, 2, 60, 10, 0, 1, 3, 0, 2, 60, 10, 0, 1, 6, 0, 2, 60, 10, 0, 1, 3, 3, 2, 60, 10, 0],
            [0, 200, 2, 60, 10, 1, 2, 60, 10, 0, 1, 3, 1, 2, 60, 10, 0],

            // A table with alignments and spans
            [0, 200, 0, 14, 9, 0, 15, 0, 0, 16, 17, 2, 50, 10, 0, 3, 0, 16, 10, 1, 0, 0, 3, 3, 0, 15, 11, 0, 16, 0, 1, 2, 0, 3, 3, 3],
            [0, 200, 0, 14, 14, 0, 15, 0, 0, 16, 0, 2, 50, 10, 0, 3, 3, 0, 15, 12, 0, 16, 16, 2, 5, 80, 0, 3, 3, 3],

            // Token elements with absolutely positioned contents, in the line, after a block, nested
            [0, 200, 1, 14, 0, 0, 1, 0, 1, 15, 0, 1, 16, 0, 3, 1, 14, 0],
        ];

        for (var i = 0; i < scenarios.Length; i++)
        {
            yield return ("math-layout-" + i.ToString(CultureInfo.InvariantCulture), scenarios[i]);
        }
    }
}
