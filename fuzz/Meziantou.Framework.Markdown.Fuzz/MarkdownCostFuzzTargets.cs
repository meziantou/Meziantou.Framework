using System.Text;
using Meziantou.Framework.Fuzzing;

namespace Meziantou.Framework.Markdown.Fuzz;

/// <summary>
/// The cost of a document: the size of the output, the memory, the time and the stack that it needs. The other targets run short
/// documents, which do not show that a construct takes quadratic or exponential resources: these ones repeat a few lines or a few
/// characters, or nest them, and compare two sizes.
/// </summary>
public static class MarkdownCostFuzzTargets
{
    // The parts of a document: a repeated part is between two separators
    private const char Separator = '\u00A7';

    private static readonly MarkdownExtensions AllExtensions = Enum.GetValues<MarkdownExtensions>().Aggregate(MarkdownExtensions.None, (all, extension) => all | extension);

    private static readonly MarkdownParseOptions[] Options =
    [
        MarkdownParseOptions.Default,
        MarkdownParseOptions.GitHubFlavored,
        new() { Extensions = MarkdownExtensions.Advanced },
        new() { Extensions = AllExtensions },
        new() { Extensions = AllExtensions & ~(MarkdownExtensions.PipeTables | MarkdownExtensions.MarkdigAutolinks) },
    ];

    private static readonly string[] BlockTokens =
    [
        "\u00A7", "\n", "\n\n", "- ", "-  ", "-\t", "1. ", "* ", "+ ", "> ", "    ", "\t", "t\n:   ", ":   ", "[a|b]", "[a|b]: /u\n", "-|-", "|a|\n", "|-|\n", "|", "a|", "-|", "| a | b |\n", "+---+\n", "+===+\n", "| a |\n",
        "[a]: /", "[a]: /u \"", "\"\n", "[a]\n", "![a]", "*[A]: ", "A ", "[^1]", "[^1]: ", "# a\n", "a\n===\n", "```\n", "~~~\n", "::: a\n", ":::\n", "^^^\n", "^^ ", "> [!NOTE]\n", "<div>\n", "<pre>", "{.a}", "---\n", "\n\n[a|b]: /u\n",
    ];

    private static readonly string[] InlineTokens =
    [
        "\u00A7", " ", "\n", "a", "*", "**", "_", "__", "~", "~~", "^", "++", "==", "`", "``", "[", "![", "]", "(", ")", "](b)", "[a](b)", "[a]", "<", ">", "<a>", "<!--", "<?", "<!A", "<![CDATA[", "\\", "\\\\", "$", "$$", "{", "}", "{.a}", " {a}", "|", ":|", "-", ":",
        "www.", "_www.a", "http://a", "_http://a", "a@b.c", "mailto:", "xmpp:", ":)", ":smile:", "\"", "'", "...", "--", "<<", ">>", "*[!]: x\n\n", "*[A]: x\n\n", "!", "&", "&amp;", "[^1]", "[ ] ", "PROJ-1",
    ];

    private static readonly string[] MathTokens =
    [
        "{", "}", "^", "_", "^{", "\\sqrt", "\\sqrt{", "\\sqrt[", "\\frac", "\\left(", "\\right)", "\\begin{CD}", "@>", "\\begin{matrix}", "\\begin{cases}", "\\begin{array}{c}", "\\begin{aligned}", "&", "\\\\", "\\text{", "$", "\\textbf{", "\\color{red}", "\\textcolor{red}{", "\\mathbb{",
        "\\hat", "\\overline{", "\\overset{", "\\boxed{", "\\phantom{", "\\operatorname{", "\\begingroup", "\\displaystyle", "\\substack{", "\\cfrac{", "\\binom", "\\not", "\\mathchoice{", "\\href{a}{", "\\class{a}{", "\\bra{", "\\underbrace{", "\\cancel{",
    ];

    // The containers and the inlines that can be nested in each other
    private static readonly string[] NestedBlocks = ["> ", "- ", "1. ", ">", "-   "];
    private static readonly (string Start, string End)[] NestedInlines = [("*", "*"), ("**", "**"), ("_", "_"), ("~~", "~~"), ("[", "]"), ("![", "](u)"), ("^", "^"), ("++", "++"), ("\"", "\"")];

    // The memory and the output grow with the text: a document made of parts that are repeated, or nested in each other, is compared
    // with the one that repeats them twice as many times
    [FuzzTarget("markdown-growth", MaxLength = 128)]
    [FuzzSeedSource(nameof(GetGrowthSeeds))]
    [FuzzDictionary(nameof(BlockTokens))]
    internal static void Grow(byte options, byte nesting, string parts)
    {
        if (parts.Length == 0)
            return;

        // The lines of the parts are indented by 0 to 4 columns more each time
        var indentation = nesting % 5;
        var parseOptions = Options[options % Options.Length];
        var count = indentation > 0 ? 24 : Math.Clamp(20_000 / parts.Length, 100, 2_000);
        var small = CreateDocument(parts, count, indentation);
        var large = CreateDocument(parts, count * 2, indentation);
        var ratio = Math.Max(2d, (double)large.Length / small.Length);

        // The limits of a document are constants: the references and the abbreviations can add 100,000 characters, which are at most 6
        // times longer as HTML, and the tables about 500,000 empty cells
        var slack = 700_000L + (parts.Contains('|', StringComparison.Ordinal) ? 0x80000 * 12L : 0);
        var tree = MarkdownSyntaxTree.ParseText(small, parseOptions);
        var largeTree = MarkdownSyntaxTree.ParseText(large, parseOptions);
        Check("ToHtml", static tree => MarkdownHtmlRenderer.ToHtml(tree), slack);
        Check("ToPlainText", static tree => MarkdownPlainTextRenderer.ToPlainText(tree), slack);
        Check("FormatText", static tree => MarkdownFormatter.FormatText(tree, options: null), 10_000);

        void Check(string name, Func<MarkdownSyntaxTree, string> action, long outputSlack)
        {
            var (length, allocated) = Measure(action, tree);
            var (largeLength, largeAllocated) = Measure(action, largeTree);
            FuzzAssert.True(largeLength <= (length * ratio * 1.5) + outputSlack, $"{name} writes {length} characters for {small.Length}, and {largeLength} for {large.Length}: {FuzzAssert.Format(parts)}");
            FuzzAssert.True(largeAllocated <= (allocated * ratio * 2.5) + (slack * 16), $"{name} allocates {allocated} bytes for {small.Length} characters, and {largeAllocated} for {large.Length}: {FuzzAssert.Format(parts)}");
        }

        static (long Length, long Allocated) Measure(Func<MarkdownSyntaxTree, string> action, MarkdownSyntaxTree tree)
        {
            var allocated = GC.GetAllocatedBytesForCurrentThread();
            var length = action(tree).Length;
            return (length, GC.GetAllocatedBytesForCurrentThread() - allocated);
        }
    }

    // The parts at the odd positions are repeated, or the whole text when it has no separator
    private static string CreateDocument(string parts, int count, int indentation)
    {
        var builder = new StringBuilder();
        var split = parts.Contains(Separator, StringComparison.Ordinal) ? parts.Split(Separator) : ["", parts];
        for (var i = 0; i < split.Length; i++)
        {
            if (i % 2 == 0)
            {
                builder.Append(split[i]);
                continue;
            }

            for (var j = 0; j < count; j++)
            {
                if (indentation == 0)
                {
                    builder.Append(split[i]);
                    continue;
                }

                foreach (var line in split[i].TrimEnd('\n').Split('\n'))
                {
                    builder.Append(line.Length == 0 ? "" : new string(' ', indentation * j)).Append(line).Append('\n');
                }
            }
        }

        return builder.ToString();
    }

    private static IEnumerable<(string Name, byte[] Data)> GetGrowthSeeds()
    {
        (byte Options, byte Nesting, string Parts)[] documents =
        [
            (2, 4, "\u00A7- a\n\nt\n:   b\n\u00A7"),
            (2, 3, "\u00A7-  [a|b]\n   -|-\n\u00A7\n[a|b]: /u\n"),
            (2, 3, "-  [a|b]\n   -|-\n"),
            (3, 4, "-\ta\n"),
            (3, 4, "- a\n\n::: b\n"),
            (0, 2, "- a\n  > b\n"),
            (0, 0, "[a]: /\u00A7u\u00A7\n\n\u00A7[a]\n"),
            (0, 0, "[a]: /u '\u00A7\"\u00A7'\n\n\u00A7![a]\n"),
            (1, 0, "|a|\n|-|\n|\u00A7x\u00A7|\n\u00A7|a|\n"),
            (1, 0, "|\u00A7a|\u00A7\n|\u00A7-|\u00A7\n\u00A7|a|\n"),
            (2, 0, "\u00A7a|\u00A7\n\u00A7-|\u00A7\n\u00A7a|b\n"),
            (2, 0, "*[A]: \u00A7x\u00A7\n\n\u00A7A "),
            (2, 0, "+---+\n\u00A7| a |\n+---+\n"),
            (2, 0, "\u00A7[^1]\n\u00A7\n[^1]: \u00A7a\n"),
            (3, 0, "\u00A7> [!NOTE]\n> a\n\n"),
            (2, 0, "|a|b|\n|-|-|\nx{.a}\n"),
            (2, 0, "|a|b|\n|-|-|{.a}\nx\n"),
        ];
        return documents.Select((document, i) => FuzzSeed.FromText($"growth-{i + 1}", [document.Options, document.Nesting], document.Parts));
    }

    // The time grows with the text of a paragraph: two parts repeated one after the other, as some searches are only slow when the
    // characters they look for are after many others. The suffix of the name makes eng/run-fuzz.ps1 turn off the hooks of the
    // comparisons, whose cost depends on the length of the text.
    [FuzzTarget("markdown-inline-cpu-time", MaxLength = 48)]
    [FuzzSeedSource(nameof(GetInlineTimeSeeds))]
    [FuzzDictionary(nameof(InlineTokens))]
    internal static void MeasureInlines(byte options, string parts)
    {
        if (parts.Length == 0)
            return;

        const int Factor = 4;
        var parseOptions = Options[options % Options.Length];
        var count = Math.Max(200, 40_000 / parts.Length);
        var small = CreateDocument(parts, count, indentation: 0);
        var large = CreateDocument(parts, count * Factor, indentation: 0);

        // The time is noisy: a document is slow when it is each time, on the CPU time of the thread
        TimeSpan elapsed = default;
        TimeSpan largeElapsed = default;
        for (var attempt = 0; attempt < 4; attempt++)
        {
            elapsed = Measure(small);
            largeElapsed = Measure(large);
            if (largeElapsed < TimeSpan.FromSeconds(1) || largeElapsed < elapsed * Factor * 2.5)
                return;
        }

        FuzzAssert.Fail($"{small.Length} characters take {elapsed}, and {large.Length} take {largeElapsed}: {FuzzAssert.Format(parts)}");

        TimeSpan Measure(string text)
        {
            var stopwatch = ThreadCpuStopwatch.StartNew();
            var tree = MarkdownSyntaxTree.ParseText(text, parseOptions);
            _ = MarkdownHtmlRenderer.ToHtml(tree);
            _ = MarkdownPlainTextRenderer.ToPlainText(tree);
            return stopwatch.Elapsed;
        }
    }

    // The inputs of the unit tests, and inputs that are known to be slow in Markdown parsers
    private static IEnumerable<(string Name, byte[] Data)> GetInlineTimeSeeds()
    {
        (byte Options, string Parts)[] texts =
        [
            (0, "\u00A7_a \u00A7\u00A7b* b_ "), (0, "\u00A7_a ` \u00A7\u00A7b* b_ ` "), (0, "\u00A7![\u00A7\u00A7[a](b)"), (0, "\u00A7[a](b) ["), (0, "a <!--"), (0, "x<?"), (0, "*a **a "), (0, "a**b c* "), (0, "\u00A7[\u00A7a\u00A7]"), (0, "[a]: /u '\u00A7<\u00A7'\n\n\u00A7[a]"), (0, "[a]: /\u00A7\u00E9\u00A7\n\n\u00A7![a]"),
            (1, "_www.a"), (1, "_http://a"), (1, "a@"), (1, "a\u00A7~a \u00A7"), (2, "_http://a"), (2, "(www.a"), (2, "\\\\$ "), (2, "{.a} "), (4, " {a}"), (2, "a|b\n\u00A7:|\u00A7-"), (2, "*[!]: x\n\n\u00A7!"), (2, "*[A]: x\n\n\u00A7A "), (3, "\"a' "), (3, ":) :a:"),
        ];
        return texts.Select((text, i) => FuzzSeed.FromText($"inline-cpu-time-{i + 1}", [text.Options], text.Parts));
    }

    // The deepest documents are rendered on a stack of 1 MB, the default size of the stack of a thread on Windows: a stack overflow
    // stops the process. The formula repeats the text, in blocks and inlines nested up to the limit.
    [FuzzTarget("markdown-stack", MaxLength = 64)]
    [FuzzSeedSource(nameof(GetStackSeeds))]
    [FuzzDictionary(nameof(MathTokens))]
    internal static void Nest(byte limit, byte block, byte otherBlock, byte inline, byte inlineDepth, string formula)
    {
        var options = new MarkdownParseOptions { Extensions = AllExtensions, MaximumNestingDepth = limit % 2 == 0 ? 128 : 256 };
        var depth = options.MaximumNestingDepth;
        var blocks = string.Concat(Enumerable.Range(0, depth).Select(i => NestedBlocks[(i % 2 == 0 ? block : otherBlock) % NestedBlocks.Length]));
        var (start, end) = NestedInlines[inline % NestedInlines.Length];
        var text = blocks + Repeat(start, inlineDepth) + "$" + Repeat(formula.ReplaceLineEndings(" "), 256) + "$" + Repeat(end, inlineDepth) + "\n";

        Exception? exception = null;
        var thread = new Thread(() =>
        {
            try
            {
                var tree = MarkdownSyntaxTree.ParseText(text, options);
                _ = MarkdownHtmlRenderer.ToHtml(tree, new() { MathRendering = MarkdownMathRendering.MathML });
                _ = MarkdownPlainTextRenderer.ToPlainText(tree);
            }
            catch (Exception ex)
            {
                exception = ex;
            }
        }, maxStackSize: 1024 * 1024);
        thread.Start();
        thread.Join();
        if (exception is not null)
        {
            System.Runtime.ExceptionServices.ExceptionDispatchInfo.Throw(exception);
        }
    }

    private static string Repeat(string text, int count) => string.Concat(Enumerable.Repeat(text, count));

    private static IEnumerable<(string Name, byte[] Data)> GetStackSeeds()
    {
        string[] formulas = ["\\begin{CD}@>", "\\begin{matrix}", "\\left(\\begin{matrix}\\sqrt", "\\sqrt{", "\\text{$", "\\color{red}{", "x^{", "\\frac", "a"];
        for (var i = 0; i < formulas.Length; i++)
        {
            yield return FuzzSeed.FromText($"stack-{i + 1}", [0, 0, 1, (byte)i, 128], formulas[i]);
            yield return FuzzSeed.FromText($"stack-largest-limit-{i + 1}", [1, 1, 1, (byte)i, 255], formulas[i]);
        }
    }
}
