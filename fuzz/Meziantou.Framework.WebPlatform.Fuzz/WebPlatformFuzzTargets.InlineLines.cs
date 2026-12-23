using System.Globalization;
using System.Text;
using Meziantou.Framework.Fuzzing;
using Meziantou.Framework.WebPlatform.Css.Layout;
using Meziantou.Framework.WebPlatform.Dom;

namespace Meziantou.Framework.WebPlatform.Fuzz;

/// <summary>
/// The target of the lines of the inline formatting contexts: each character of the input adds a word, a break or an inline box
/// (floats, ruby, isolates, spans...) to a block, or closes the last inline box. The block is laid out with each of its styles
/// (wrapping, justification, direction...) with the verification of the incremental layout
/// (<see cref="LayoutEngine.VerifyIncrementalLayout"/>), and each visible character is on exactly one line.
/// </summary>
public static partial class WebPlatformFuzzTargets
{
    private const int InlineLinesMaxLength = 96;

    private const string InlineLinesStyleSheet = """
        <!DOCTYPE html><style>
        body { margin: 0; font: 16px serif } #t { width: 130px; overflow-wrap: anywhere }
        .l { float: left; width: 22px; height: 30px } .r { float: right; width: 50px; height: 12px } .o { float: left; width: 40px; height: 40px; shape-outside: circle(50%) }
        .p { padding: 0 3px; border: 1px solid } .u { font-size: 24px; vertical-align: super } .i { display: inline-block; width: 20px; height: 9px }
        .balance { text-wrap-style: balance } .pretty { text-wrap-style: pretty } .justify { text-align: justify } .pre { white-space: pre-wrap; tab-size: 3 } .rtl { direction: rtl }
        .plaintext { unicode-bidi: plaintext } .break { word-break: break-all } .narrow { width: 45px !important } .vertical { writing-mode: vertical-rl; width: auto !important; height: 90px } .sans { font: 20px 'Open Sans', sans-serif }
        </style><div id=t lang=en>
        """;

    private static readonly string[] InlineLinesClasses = ["balance", "narrow", "justify", "sans", "pre", "rtl", "plaintext", "pretty", "break", "vertical"];

    /// <summary>The markup of the characters of the input, from 'a'. An element is closed by a '/' or at the end of the block.</summary>
    private static readonly string[] InlineLinesTokens =
    [
        "a ", "XX XX XX ", "To Va VAT Way ", "supercalifragilistic ", "co\u00ADop\u00ADer\u00ADate ", "\u05D0\u05D1\u05D2 ", "\u0633\u0644\u0627\u0645 ", "12-34 ", "\t", "\n", "<br>", "<wbr>", "\u65E5\u672C\u8A9E",
        "<i class=l></i>", "<i class=r></i>", "<i class=o></i>", "<i class=i></i>",
        "<span>", "<span class=p>", "<span class=u>", "<bdi>", "<bdo dir=rtl>", "<ruby>", "<rt>", "<ruby>b<rt>c</ruby>", "e\u0301\U0001F600 ",
    ];

    private static string[] InlineLinesCharacters => ["/", .. Enumerable.Range(0, InlineLinesTokens.Length).Select(static i => ((char)('a' + i)).ToString())];

    [FuzzTarget("webplatform-inline-lines", MaxLength = InlineLinesMaxLength)]
    [FuzzSeedSource(nameof(GetInlineLinesSeeds))]
    [FuzzDictionary(nameof(InlineLinesCharacters))]
    public static void InlineLines(string input)
    {
        if (input.Length > InlineLinesMaxLength)
        {
            input = input[..InlineLinesMaxLength];
        }

        var markup = new StringBuilder(InlineLinesStyleSheet);
        var openElements = new Stack<string>();
        foreach (var value in input)
        {
            if (value == '/')
            {
                if (openElements.TryPop(out var name))
                {
                    markup.Append("</").Append(name).Append('>');
                }

                continue;
            }

            var token = InlineLinesTokens[(int)((uint)(value - 'a') % (uint)InlineLinesTokens.Length)];
            markup.Append(token);
            if (token is ['<', .., '>'] && !token.Contains('/', StringComparison.Ordinal) && token is not ("<br>" or "<wbr>"))
            {
                openElements.Push(token[1..^1].Split(' ')[0]);
            }
        }

        var html = markup.ToString();
        var previousLayout = LayoutEngine.VerifyIncrementalLayout;
        LayoutEngine.VerifyIncrementalLayout = true;
        try
        {
            using var context = new BrowsingContext(new BrowsingContextOptions { TimeProvider = FrozenTimeProvider.Instance, Viewport = new ViewportOptions { Width = 200, Height = 300 } });
            var document = context.Navigate("https://example.com/", _ => html);
            var element = document.GetElementById("t")!;
            CheckInlineLines(document, element, html);
            foreach (var name in InlineLinesClasses)
            {
                element.ClassList.Toggle(name);
                CheckInlineLines(document, element, html);

                // (the styles are combined with the balanced lines)
                if (name is not "balance")
                {
                    element.ClassList.Toggle(name);
                    CheckInlineLines(document, element, html);
                }
            }
        }
        finally
        {
            LayoutEngine.VerifyIncrementalLayout = previousLayout;
        }
    }

    private static void CheckInlineLines(Document document, Element element, string html)
    {
        var layoutEngine = document.GetLayoutEngine();
        layoutEngine.EnsureLayout();
        foreach (var node in element.Descendants())
        {
            if (node is not Text { Data.Length: > 0 } text)
                continue;

            // (an annotation that has the text of its base is hidden: https://drafts.csswg.org/css-ruby/#autohide)
            var mayBeHidden = text.ParentElement?.Closest("rt") is not null;
            var lines = new int[text.Data.Length];
            foreach (var fragment in layoutEngine.GetTextFragments(text))
            {
                for (var i = fragment.Start; i < fragment.End; i++)
                {
                    lines[i]++;
                }
            }

            for (var i = 0; i < lines.Length; i++)
            {
                var isVisible = !char.IsWhiteSpace(text.Data[i]) && text.Data[i] != '\u00AD' && !mayBeHidden;
                FuzzAssert.True(isVisible ? lines[i] == 1 : lines[i] <= 1, string.Create(CultureInfo.InvariantCulture, $"the character {i} of '{text.Data}' is on {lines[i]} lines with the class '{element.ClassName}': {html[InlineLinesStyleSheet.Length..]}"));
            }
        }
    }

    private static IEnumerable<(string Name, byte[] Data)> GetInlineLinesSeeds()
    {
        string[] values =
        [
            // Groups of balanced lines next to floats
            "nbbkbkbbbkaaaa",
            "bobkbbbknbb",
            "pcccckccck",

            // Tabs, justified words, soft hyphens
            "aiaiaiaijcccjai",
            "aeedcehe",

            // Nested ruby
            "bwawbxa/x/a/bwaxwbxb//b",
            "fwwwfxa/xb/xc/b",

            // Nested isolates and overrides, forced breaks in them
            "auafubukasavk/ka/b/a/gk/f",
            "ruuuuuuuuuuakakakakakak",
            "tuftkfsvgabc/a/b/cj",

            // Lines whose edges are shaped again
            "cccccccccccc",
            "zczgmgzcslc/omzk",

            // Paragraphs without strong character
            "hkhkfkhkhkakh",
        ];
        for (var i = 0; i < values.Length; i++)
        {
            yield return ("inline-lines-" + i.ToString(CultureInfo.InvariantCulture), Encoding.UTF8.GetBytes(values[i]));
        }
    }
}
