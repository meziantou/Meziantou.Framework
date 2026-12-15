using System.Globalization;
using System.Text;
using Meziantou.Framework.Fuzzing;
using Meziantou.Framework.WebPlatform.Dom;

namespace Meziantou.Framework.WebPlatform.Fuzz;

/// <summary>
/// The target of the <c>::first-line</c> style in the rendered text (<c>innerText</c>): the input is decoded to a width, a
/// <c>white-space</c> value and a text of lowercase words, spaces, bold words and forced line breaks, in a block whose
/// <c>::first-line</c> is uppercased. The first line comes from the line breaking of the layout. The rendered text is the one of
/// the same block without <c>::first-line</c> rule, with its first characters uppercased: the uppercase letters are a prefix of
/// the text, which ends before the first line break.
/// </summary>
public static partial class WebPlatformFuzzTargets
{
    private const int FirstLineInnerTextMaxItems = 60;

    private static readonly string[] FirstLineInnerTextWhiteSpaces = ["normal", "pre-wrap", "nowrap", "pre-line"];

    /// <summary>The tokens of the target: a width and a white-space value, a word, a bold word, a space, a line break.</summary>
    private static byte[][] FirstLineInnerTextTokens => FuzzDictionary.Binary("(\u0000", "\u0005", "E", "\u0080", "À");

    /// <summary>Decodes the input to a block with an uppercase <c>::first-line</c>, and checks its rendered text.</summary>
    [FuzzTarget("webplatform-first-line-inner-text")]
    [FuzzSeedSource(nameof(GetFirstLineInnerTextSeeds))]
    [FuzzDictionary(nameof(FirstLineInnerTextTokens))]
    public static void FirstLineInnerText(ReadOnlySpan<byte> data)
    {
        var position = 0;
        byte Next(ReadOnlySpan<byte> input) => position < input.Length ? input[position++] : (byte)0;

        var width = Next(data);
        var whiteSpace = FirstLineInnerTextWhiteSpaces[Next(data) % FirstLineInnerTextWhiteSpaces.Length];
        var html = new StringBuilder();
        for (var count = 0; position < data.Length && count < FirstLineInnerTextMaxItems; count++)
        {
            var value = Next(data);
            var word = new string((char)('a' + (value % 26)), (value % 7) + 1);
            html.Append((value >> 6) switch
            {
                0 => word,
                1 => "<b>" + word + "</b>",
                2 => " ",
                _ => "<br>",
            });
        }

        var style = string.Create(CultureInfo.InvariantCulture, $"font: 10px/1 Ahem; width: {width}px; white-space: {whiteSpace}");
        var markup = $"<!DOCTYPE html><style>#f::first-line {{ text-transform: uppercase }}</style><div id=f style='{style}'>{html}</div><div id=n style='{style}'>{html}</div>";
        using var context = new BrowsingContext(new BrowsingContextOptions { TimeProvider = FrozenTimeProvider.Instance });
        var document = context.Navigate("https://example.com/", _ => markup);
        var withFirstLine = ((HtmlElement)document.GetElementById("f")!).InnerText;
        var without = ((HtmlElement)document.GetElementById("n")!).InnerText;

        // Only the case of the letters of the first line changes
        FuzzAssert.Equal(without, withFirstLine.ToLowerInvariant(), "the rendered text without the text-transform of ::first-line");

        // The uppercase letters are a prefix of the text, before the first line break
        var firstLowercase = withFirstLine.AsSpan().IndexOfAnyInRange('a', 'z');
        var lastUppercase = withFirstLine.AsSpan().LastIndexOfAnyInRange('A', 'Z');
        FuzzAssert.True(firstLowercase < 0 || lastUppercase < firstLowercase, "the uppercase letters are a prefix of the rendered text");
        var firstBreak = withFirstLine.IndexOf('\n', StringComparison.Ordinal);
        FuzzAssert.True(firstBreak < 0 || lastUppercase < firstBreak, "the uppercase letters are before the first line break");
    }

    /// <summary>
    /// The seeds: the scenarios of the unit tests (a narrow block, a word in a bold element, a block wide enough for the text)
    /// and of WPT html/dom/elements/the-innertext-and-outertext-properties/getter.html, with the white-space values.
    /// </summary>
    private static IEnumerable<(string Name, byte[] Data)> GetFirstLineInnerTextSeeds()
    {
        byte[][] scenarios =
        [
            // <div style='width:0'>abc def</div>
            [0, 0, 2, 128, 3],
            [0, 0, 2, 128, 67],
            [200, 0, 2, 128, 67, 128, 6],

            // A forced line break, preserved spaces, no wrapping, preserved segment breaks
            [200, 0, 2, 192, 3],
            [30, 1, 2, 128, 128, 3, 128, 4],
            [30, 2, 2, 128, 3, 128, 4],
            [30, 3, 2, 128, 3, 192, 4],
        ];

        for (var i = 0; i < scenarios.Length; i++)
        {
            yield return ("first-line-inner-text-" + i.ToString(CultureInfo.InvariantCulture), scenarios[i]);
        }
    }
}
