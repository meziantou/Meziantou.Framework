using System.Text;
using Meziantou.Framework.Fuzzing;
using Meziantou.Framework.WebPlatform.Css.Cascade;
using Meziantou.Framework.WebPlatform.Dom;

namespace Meziantou.Framework.WebPlatform.Fuzz;

/// <summary>
/// The target of the texts of the substitutions whose parsing is reused between the elements (see <c>LongSubstitutionCache</c>):
/// the lines of the input are the declarations of nested elements, then the ones that replace them. The computed values are the
/// same when all the texts are reused as when none is.
/// </summary>
public static partial class WebPlatformFuzzTargets
{
    private const int LongSubstitutionsMaxLength = 1024;
    private const int LongSubstitutionsMaxChanges = 8;

    private static readonly string[] LongSubstitutionsProperties =
        ["--a", "--b", "--c", "--r", "--n", "color", "width", "margin-left", "font-family", "font-size", "background-image", "content", "transform"];

    private static string[] LongSubstitutionsTokens =>
    [
        "--a: ", "--b: ", "--c: ", "--r: ", "--n: ", "var(--a)", "var(--b)", "var(--c, ", "var(--r)", "var(--u, ", "env(x, ", "attr(title)", "attr(title type(*))", "if(style(--a: ", "): ", "; else: ",
        "--f(", "inherit(--a)", "ident(", "color: ", "width: ", "margin: ", "font: ", "font-family: ", "font-size: ", "background-image: url(", "content: ", "transform: ",
        "inherit", "initial", "unset", "revert-layer", "calc(", "/**/", "\n", ";", "!important", "1px", "2em", "red", "\"", "'", "\\", "{}", "[]",
    ];

    [FuzzTarget("webplatform-long-substitutions")]
    [FuzzSeedSource(nameof(GetLongSubstitutionsSeeds))]
    [FuzzDictionary(nameof(LongSubstitutionsTokens))]
    public static void LongSubstitutions(string input)
    {
        if (input.Length > LongSubstitutionsMaxLength)
        {
            input = input[..LongSubstitutionsMaxLength];
        }

        var lines = input.Split('\n');
        const string Style = """
            <!DOCTYPE html><style>
            @property --r { syntax: '<length>'; inherits: false; initial-value: 3px }
            @property --n { syntax: '<custom-ident>#'; inherits: true; initial-value: none }
            @function --f(--p) { result: var(--p) var(--a) }
            @keyframes k { from, to { --b: var(--a) } }
            .k { animation: k 10s }
            </style>
            """;
        const string Body = "<div title='1px'><p title='var(--a)'><b></b><b class=k></b></p><p class=k><b></b><b title=red></b></p></div>";
        using var reusedContext = CreateContext();
        using var context = CreateContext();
        var reused = Load(reusedContext, minTextLength: 0);
        var expected = Load(context, minTextLength: int.MaxValue);
        var reusedElements = reused.Body!.QuerySelectorAll("*").Cast<HtmlElement>().ToArray();
        var expectedElements = expected.Body!.QuerySelectorAll("*").Cast<HtmlElement>().ToArray();
        for (var i = 0; i < Math.Min(lines.Length, expectedElements.Length); i++)
        {
            SetStyle(i, lines[i]);
        }

        Verify();
        for (var i = expectedElements.Length; i < Math.Min(lines.Length, expectedElements.Length + LongSubstitutionsMaxChanges); i++)
        {
            SetStyle(i % expectedElements.Length, lines[i]);
            Verify();
        }

        static BrowsingContext CreateContext() => new(new BrowsingContextOptions { TimeProvider = FrozenTimeProvider.Instance });

        static Document Load(BrowsingContext context, int minTextLength)
        {
            var document = context.Navigate("https://example.com/", _ => Style + Body);
            document.GetStyleEngine().LongSubstitutions.MinTextLength = minTextLength;
            return document;
        }

        void SetStyle(int index, string declarations)
        {
            reusedElements[index].SetAttribute("style", declarations);
            expectedElements[index].SetAttribute("style", declarations);
        }

        void Verify()
        {
            for (var i = 0; i < expectedElements.Length; i++)
            {
                var reusedStyle = reused.DefaultView!.GetComputedStyle(reusedElements[i]);
                var expectedStyle = expected.DefaultView!.GetComputedStyle(expectedElements[i]);
                foreach (var property in LongSubstitutionsProperties)
                {
                    FuzzAssert.Equal(expectedStyle.GetPropertyValue(property), reusedStyle.GetPropertyValue(property), property);
                }
            }
        }
    }

    private static IEnumerable<string> GetLongSubstitutionsSeeds()
    {
        yield return "";
        yield return "--a: red; --b: var(--a)\ncolor: var(--b)\ncolor: var(--u, var(--b))\n--a: blue; color: var(--b)\ncolor: var(--b)\ncolor: var(--a)\ncolor: var(--u)\n--a: green\n--b: var(--b)";
        yield return "--a: 1; --b: px\n--c: var(--a)var(--b); width: var(--c)\nwidth: calc(var(--a) * 2px)\nmargin: var(--a)px 2px\nfont: 2em var(--a)\n--r: 2em; width: var(--r)\n--r: inherit; width: var(--r)\n--a: 3";
        yield return "--a: A, B; --n: var(--a)\nfont-family: var(--n)\nfont: 10px var(--a), C\n--n: C; font-family: var(--n)\nfont-family: inherit\nfont-family: inherit(--a)\nfont-family: var(--a), var(--a)\n--a: 1px\n--a: B\n";
        yield return "--a: url(a.png)\nbackground-image: attr(title type(*))\nbackground-image: var(--a)\n--a: attr(title); content: var(--a)\ncolor: attr(title type(*), red)\ncontent: --f(\"x\")\ncolor: if(style(--a: 1): red; else: blue)";

        // A text that is long with the default threshold
        var families = string.Join(", ", Enumerable.Range(0, 30).Select(static i => "Family" + (char)('A' + (i % 26))));
        yield return new StringBuilder("--a: ").Append(families).Append("\nfont-family: var(--a)\nfont: 1em var(--a)\nfont-family: var(--u, var(--a))\n--a: inherit; font-family: var(--a)").ToString();
    }
}
