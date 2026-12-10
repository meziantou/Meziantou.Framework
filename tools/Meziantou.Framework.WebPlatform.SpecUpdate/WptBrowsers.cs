using System.Globalization;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace SpecUpdate;

/// <summary>
/// The results of the browsers (Chrome, Firefox and Safari) on <see href="https://wpt.fyi">wpt.fyi</see> for the tests of the
/// web-platform-tests (tests/Meziantou.Framework.WebPlatform.Wpt/wpt-browsers.json): the coverage pages show, for each test
/// that the library does not pass, the browsers that pass it, so that a reason that contradicts the browsers (e.g. a
/// <c>TEST BUG</c> that every browser passes) stands out. The file is written by <c>SpecUpdate wpt-browsers</c> from the
/// aligned runs of wpt.fyi (the three browsers run at the same revision) nearest to the pinned revision, so that the
/// generation of the pages does not need the network.
/// </summary>
internal static class WptBrowsers
{
    public const string FileName = "wpt-browsers.json";

    /// <summary>The browsers, in the order of the results, with the letter that names them in the file and in the pages.</summary>
    public static readonly (string Product, char Letter, string Name)[] Browsers = [("chrome", 'C', "Chrome"), ("firefox", 'F', "Firefox"), ("safari", 'S', "Safari")];

    /// <summary>The result of a browser for a test whose variants it does not pass.</summary>
    public const char Failing = '-';

    /// <summary>The result of a browser for a test when it does not fail any variant that it runs but does not run every variant (a variant is missing from its results).</summary>
    public const char Unknown = '?';

    /// <summary>
    /// The aligned runs are searched from the date of the pinned revision to this delay after it: the runs of the revision
    /// itself are rare (wpt.fyi runs a few revisions a day), so the first runs after it are used.
    /// </summary>
    private static readonly TimeSpan SearchWindow = TimeSpan.FromDays(7);

    /// <summary>
    /// Downloads the results of the browsers and returns the content of <see cref="FileName"/>: for each test file of
    /// <paramref name="tests"/> (the tests that the library does not pass: the file is only read for them), one letter per
    /// browser (<see cref="Browsers"/>): its letter when it passes the test, <see cref="Failing"/> when it does not, and
    /// <see cref="Unknown"/> when it does not run every variant and passes the ones it runs.
    /// </summary>
    public static async Task<string> CreateAsync(HttpClient http, string commit, DateTimeOffset commitDate, string manifestPath, IReadOnlySet<string> tests, Func<Uri, Task<Stream>> getStream, TextWriter log)
    {
        var runs = await FindAlignedRunsAsync(http, commitDate);
        var revision = runs[0].Revision;
        log.WriteLine($"Using the aligned runs of wpt.fyi at the revision {revision}: {string.Join(", ", runs.Select(r => $"{r.Product} {r.Version}"))}");

        var summaries = new List<Dictionary<string, (char Status, int Passed, int Total)>>();
        foreach (var run in runs)
        {
            log.WriteLine($"Downloading {run.ResultsUrl}");
            await using var stream = await getStream(run.ResultsUrl);
            summaries.Add(await ReadSummaryAsync(stream));
        }

        var results = new SortedDictionary<string, string>(StringComparer.Ordinal);
        using (var manifest = WptManifest.Open(manifestPath))
        {
            foreach (var type in (string[])["testharness", "reftest", "print-reftest", "crashtest"])
            {
                foreach (var (path, variants) in WptManifest.ReadItems(manifest, type))
                {
                    if (!tests.Contains(path))
                        continue;

                    // The same variants as the ones that the coverage counts (WptCoverage.ReadTestharnessTests). The URLs of the
                    // manifest are relative to the root of the test suite, the ones of wpt.fyi start with '/'
                    var urls = variants
                        .Select(variant => "/" + (variant[0].ValueKind is JsonValueKind.String ? variant[0].GetString()!.TrimStart('/') : path))
                        .Where(url => type is not "testharness" || WptCoverage.IsCountedTestharnessUrl(path, url))
                        .ToList();
                    if (urls.Count == 0)
                        continue;

                    results[path] = string.Concat(summaries.Select((summary, index) => GetResult(summary, urls, Browsers[index].Letter)));
                }
            }
        }

        // The other files that the library runs (e.g. the manual tests, which wpt.fyi does not run)
        foreach (var path in tests.Where(path => !results.ContainsKey(path)))
        {
            results[path] = new string(Unknown, Browsers.Length);
        }

        using var output = new MemoryStream();
        using (var writer = new Utf8JsonWriter(output, new JsonWriterOptions { Indented = true, Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping }))
        {
            writer.WriteStartObject();
            writer.WriteString("format", $"Generated by 'dotnet run --project tools/Meziantou.Framework.WebPlatform.SpecUpdate -- wpt-browsers'. The results of the browsers on wpt.fyi for the tests of the WPT revision {commit} that the library does not pass: " +
                $"one letter per browser ({string.Join(", ", Browsers.Select(b => $"{b.Letter}: {b.Name}"))}) when it passes every variant of the test, '{Failing}' when it does not, '{Unknown}' when it does not run every variant and passes the ones it runs.");
            writer.WriteString("revision", revision);
            writer.WriteStartObject("runs");
            foreach (var run in runs)
            {
                writer.WriteString(run.Product, run.Version);
            }

            writer.WriteEndObject();
            writer.WriteStartObject("tests");
            foreach (var (path, result) in results)
            {
                writer.WriteString(path, result);
            }

            writer.WriteEndObject();
            writer.WriteEndObject();
        }

        return System.Text.Encoding.UTF8.GetString(output.ToArray()).ReplaceLineEndings("\n") + "\n";

        // Failing when a variant that the browser runs fails, the letter of the browser when it runs and passes every variant, and unknown otherwise
        static char GetResult(Dictionary<string, (char Status, int Passed, int Total)> summary, List<string> urls, char letter)
        {
            var missing = false;
            foreach (var url in urls)
            {
                if (!summary.TryGetValue(url, out var result))
                {
                    missing = true;
                    continue;
                }

                if (result.Status is not ('O' or 'P') || result.Passed != result.Total)
                    return Failing;
            }

            return missing ? Unknown : letter;
        }
    }

    /// <summary>Reads <see cref="FileName"/>: the revision of the runs, the versions of the browsers, and the results by test file.</summary>
    public static BrowserResults Read(string path)
    {
        if (!File.Exists(path))
            return new BrowserResults(Revision: null, Runs: [], Tests: new Dictionary<string, string>(StringComparer.Ordinal));

        using var document = JsonDocument.Parse(File.ReadAllText(path));
        var root = document.RootElement;
        var runs = root.GetProperty("runs").EnumerateObject().Select(p => (p.Name, p.Value.GetString()!)).ToList();
        var tests = root.GetProperty("tests").EnumerateObject().ToDictionary(p => p.Name, p => p.Value.GetString()!, StringComparer.Ordinal);
        return new BrowserResults(root.GetProperty("revision").GetString(), runs, tests);
    }

    /// <summary>
    /// Returns the aligned runs (the three browsers at the same revision, labeled <c>master</c> and <c>experimental</c>: Chrome
    /// Canary or Dev, Firefox Nightly, Safari Technology Preview) of the first revision at or after the date of the pinned revision.
    /// </summary>
    private static async Task<List<Run>> FindAlignedRunsAsync(HttpClient http, DateTimeOffset commitDate)
    {
        var products = string.Join(',', Browsers.Select(b => b.Product));
        var url = new Uri(string.Create(CultureInfo.InvariantCulture,
            $"https://wpt.fyi/api/runs?products={products}&label=master&label=experimental&aligned=true&max-count=100&from={Uri.EscapeDataString(commitDate.UtcDateTime.ToString("o", CultureInfo.InvariantCulture))}&to={Uri.EscapeDataString((commitDate + SearchWindow).UtcDateTime.ToString("o", CultureInfo.InvariantCulture))}"));
        var json = JsonNode.Parse(await http.GetStringAsync(url))!.AsArray();
        var runs = json.Select(run => new Run(
            (string)run!["browser_name"]!,
            (string)run["browser_version"]!,
            (string)run["full_revision_hash"]!,
            DateTimeOffset.Parse((string)run["time_start"]!, CultureInfo.InvariantCulture),
            new Uri((string)run["results_url"]!))).ToList();

        // The first revision that every browser ran (the runs of a revision are aligned)
        var aligned = runs
            .GroupBy(run => run.Revision, StringComparer.Ordinal)
            .Where(group => Browsers.All(browser => group.Any(run => run.Product == browser.Product)))
            .OrderBy(group => group.Min(run => run.Start))
            .FirstOrDefault()
            ?? throw new InvalidOperationException($"wpt.fyi has no aligned run of {products} in the {SearchWindow.TotalDays} days after {commitDate:o}");

        return [.. Browsers.Select(browser => aligned.Where(run => run.Product == browser.Product).OrderBy(run => run.Start).First())];
    }

    /// <summary>
    /// Reads a summary of the results of a run (<c>*-summary_v2.json.gz</c>): an object whose keys are the URLs of the tests and
    /// whose values are <c>{ "s": status, "c": [passed, total] }</c>, where the status is the first letter of the harness status
    /// (<c>O</c>: OK, <c>P</c>: PASS, <c>F</c>: FAIL, <c>E</c>: ERROR, <c>T</c>: TIMEOUT, <c>C</c>: CRASH, <c>S</c>: SKIP...) and the counts are the subtests.
    /// </summary>
    private static async Task<Dictionary<string, (char Status, int Passed, int Total)>> ReadSummaryAsync(Stream stream)
    {
        using var document = await JsonDocument.ParseAsync(stream);
        var result = new Dictionary<string, (char Status, int Passed, int Total)>(StringComparer.Ordinal);
        foreach (var test in document.RootElement.EnumerateObject())
        {
            var status = test.Value.GetProperty("s").GetString()!;
            var counts = test.Value.GetProperty("c");
            result[test.Name] = (status.Length > 0 ? status[0] : Unknown, counts[0].GetInt32(), counts[1].GetInt32());
        }

        return result;
    }

    private sealed record Run(string Product, string Version, string Revision, DateTimeOffset Start, Uri ResultsUrl);

    /// <summary>The content of <see cref="FileName"/>. <see cref="Revision"/> is null when the file does not exist.</summary>
    internal sealed record BrowserResults(string? Revision, IReadOnlyList<(string Product, string Version)> Runs, IReadOnlyDictionary<string, string> Tests);
}
