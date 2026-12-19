using ChromiumDiff;

// Differential testing of the HTML parser: each input of the corpus is parsed by Chromium (Playwright) and by the
// library, as a document and as a fragment in many context elements, with the scripting disabled and enabled, and the
// trees (html5lib format), the serializations and the trees of the serializations are compared (see TreeComparison.cs).
// The differences that are deviations of Chromium from the HTML Standard are listed with their reason in
// known-differences.json.
//
// Usage:
//   ChromiumDiff install [--with-deps]                installs the Chromium build of Playwright (and its system dependencies)
//   ChromiumDiff [--filter <text>] [--pages]          compares the trees of the corpus: the tree construction tests, the
//                [--corpus <dir>] [--report <file>]   seeds of the fuzzing target and the documents of parse-corpus
//                [--exclude-nul] [--no-tests]         (unless --no-tests), the pages of pages.txt and parse-pages.txt
//                [--generate <count>] [--seed <n>]    (--pages, downloaded once, only parsed as documents), the files of
//                [--documents | --fragments]          the --corpus directories (without the inputs that contain U+0000
//                [--context <name>]...                with --exclude-nul), and <count> generated inputs; only as
//                [--parallelism <n>]                  documents or as fragments, in the given contexts (e.g. "td",
//                [--browser chromium|firefox|webkit]  "svg path", "body quirks"); --browser compares with another
//                [--minimize]                         browser, to triage the differences; --minimize reduces the input
//                                                     of each unexpected difference
//   ChromiumDiff --layout [--filter <text>]           compares the layout of the pages of pages.txt (with --pages or
//                [--pages] [--corpus <dir>]           without --corpus) and of the HTML files of the --corpus directories
//                [--record] [--tolerance <px>]        (see LayoutComparison.cs); --record records the subresources of
//                [--viewport <width>x<height>]        the pages again
//                [--max-differences <n>]               --inspect prints the computed values of the elements that
//                [--inspect <selector>]               match the selector in both (the --properties, or a default
//                [--properties <name,name...>]        list), to triage the differences
//                [--report <file>] [--json <file>]
//   ChromiumDiff --render [--filter <text>]           compares the exports of the fixtures of render-corpus by Playwright
//                [--scenario <name>]...               (page.screenshot, page.pdf) and by the library (TakeScreenshot,
//                [--corpus <dir>]... [--pages]        PrintToPdf, RenderPages) in the scenarios of RenderScenarios.cs (see
//                [--record] [--out <dir>]             RenderComparison.cs); the images and report.html are written in --out
//                [--rasterizer pdftoppm|meziantou]    (artifacts/chromium-diff/render by default), --summary writes the
//                [--summary <file>] [--no-fail]       summary in Markdown (render-parity.md)
//   ChromiumDiff --print [--filter <text>]            compares the text of the documents printed to PDF by Playwright
//                [--scenario <name>]...               (page.pdf) and by the library (PrintToPdf), with the scripts
//                [--corpus <dir>]...                  enabled: the pages, the lines and their positions (see
//                [--generate <count>] [--seed <n>]    PrintComparison.cs), of the documents of print-corpus, of the --corpus
//                [--out <dir>] [--no-fail]            directories and <count> generated documents; the documents that
//                                                     differ are written in --out (artifacts/chromium-diff/print by default)
var root = FindRoot();
if (args is ["install", .. var installOptions])
    return Microsoft.Playwright.Program.Main(["install", .. installOptions, "chromium"]);

string? filter = null;
string? reportPath = null;
var pages = false;
var excludeNul = false;
var layout = false;
var record = false;
var tolerance = 1.0;
var viewportWidth = 1280;
var viewportHeight = 800;
var maxDifferences = 10;
string? jsonReportPath = null;
string? inspect = null;
string[]? inspectedProperties = null;
var tests = true;
var generate = 0;
var seed = 1;
var documents = true;
var fragments = true;
HashSet<string>? contexts = null;
int? parallelism = null;
var browser = "chromium";
var minimize = false;
var corpusDirectories = new List<string>();
var render = false;
var print = false;
HashSet<string>? scenarios = null;
string? outputDirectory = null;
string? rasterizer = null;
string? summaryPath = null;
var noFail = false;
for (var i = 0; i < args.Length; i++)
{
    switch (args[i])
    {
        case "--filter":
            filter = args[++i];
            break;
        case "--corpus":
            corpusDirectories.Add(args[++i]);
            break;
        case "--pages":
            pages = true;
            break;
        case "--exclude-nul":
            // Chromium handles U+0000 in its input preprocessor: it drops the NULs in the data state (e.g. a NUL before
            // the DOCTYPE does not switch to quirks mode) and replaces them by U+FFFD in the other states (e.g. "<\0" in a
            // text is "<\uFFFD" instead of "<"). The fuzzing corpora have many NULs.
            excludeNul = true;
            break;
        case "--report":
            reportPath = args[++i];
            break;
        case "--layout":
            layout = true;
            break;
        case "--render":
            render = true;
            break;
        case "--print":
            print = true;
            break;
        case "--scenario":
            (scenarios ??= new HashSet<string>(StringComparer.Ordinal)).Add(args[++i]);
            break;
        case "--out":
            outputDirectory = args[++i];
            break;
        case "--rasterizer":
            rasterizer = args[++i];
            break;
        case "--summary":
            summaryPath = args[++i];
            break;
        case "--no-fail":
            noFail = true;
            break;
        case "--record":
            record = true;
            break;
        case "--tolerance":
            tolerance = double.Parse(args[++i], System.Globalization.CultureInfo.InvariantCulture);
            break;
        case "--viewport":
            var size = args[++i].Split('x');
            viewportWidth = int.Parse(size[0], System.Globalization.CultureInfo.InvariantCulture);
            viewportHeight = int.Parse(size[1], System.Globalization.CultureInfo.InvariantCulture);
            break;
        case "--max-differences":
            maxDifferences = int.Parse(args[++i], System.Globalization.CultureInfo.InvariantCulture);
            break;
        case "--inspect":
            inspect = args[++i];
            break;
        case "--properties":
            inspectedProperties = args[++i].Split(',');
            break;
        case "--json":
            jsonReportPath = args[++i];
            break;
        case "--no-tests":
            tests = false;
            break;
        case "--generate":
            generate = int.Parse(args[++i], System.Globalization.CultureInfo.InvariantCulture);
            break;
        case "--seed":
            seed = int.Parse(args[++i], System.Globalization.CultureInfo.InvariantCulture);
            break;
        case "--documents":
            fragments = false;
            break;
        case "--fragments":
            documents = false;
            break;
        case "--context":
            (contexts ??= new HashSet<string>(StringComparer.Ordinal)).Add(args[++i]);
            break;
        case "--minimize":
            minimize = true;
            break;
        case "--browser":
            browser = args[++i];
            break;
        case "--parallelism":
            parallelism = int.Parse(args[++i], System.Globalization.CultureInfo.InvariantCulture);
            break;
        default:
            Console.Error.WriteLine($"Unknown argument '{args[i]}'");
            return 1;
    }
}

if (print)
{
    var printOptions = new PrintOptionsSet
    {
        Filter = filter,
        Scenarios = scenarios,
        Generate = generate,
        Seed = seed,
        OutputDirectory = Path.GetFullPath(outputDirectory ?? Path.Combine(root, "artifacts", "chromium-diff", "print")),
        NoFail = noFail,
    };

    printOptions.CorpusDirectories.AddRange(corpusDirectories);
    return await PrintComparison.RunAsync(root, printOptions);
}

if (render)
{
    var renderOptions = new RenderOptions
    {
        Filter = filter,
        Scenarios = scenarios,
        Pages = pages,
        Record = record,
        OutputDirectory = Path.GetFullPath(outputDirectory ?? Path.Combine(root, "artifacts", "chromium-diff", "render")),
        Rasterizer = rasterizer,
        SummaryPath = summaryPath is null ? null : Path.GetFullPath(summaryPath),
        NoFail = noFail,
    };

    renderOptions.CorpusDirectories.AddRange(corpusDirectories);
    return await RenderComparison.RunAsync(root, renderOptions);
}

if (layout)
{
    var layoutOptions = new LayoutOptions
    {
        Filter = filter,
        ReportPath = reportPath,
        JsonReportPath = jsonReportPath,
        Pages = pages || corpusDirectories.Count == 0,
        Record = record,
        Width = viewportWidth,
        Height = viewportHeight,
        Tolerance = tolerance,
        MaxDifferences = maxDifferences,
        Inspect = inspect,
        InspectedProperties = inspectedProperties ?? LayoutOptions.DefaultInspectedProperties,
    };

    layoutOptions.CorpusDirectories.AddRange(corpusDirectories);
    return await LayoutComparison.RunAsync(root, layoutOptions);
}

var treeOptions = new TreeComparisonOptions
{
    Filter = filter,
    ReportPath = reportPath,
    Tests = tests,
    Pages = pages,
    ExcludeNul = excludeNul,
    Generate = generate,
    Seed = seed,
    Documents = documents,
    Fragments = fragments,
    Contexts = contexts,
    Browser = browser,
    Minimize = minimize,
};

if (parallelism is { } value)
{
    treeOptions.Parallelism = value;
}

treeOptions.CorpusDirectories.AddRange(corpusDirectories);
return await TreeComparison.RunAsync(root, treeOptions);

static string FindRoot()
{
    var directory = AppContext.BaseDirectory;
    while (directory is not null && !File.Exists(Path.Combine(directory, "Meziantou.Framework.slnx")))
    {
        directory = Path.GetDirectoryName(directory);
    }

    return directory ?? Directory.GetCurrentDirectory();
}
