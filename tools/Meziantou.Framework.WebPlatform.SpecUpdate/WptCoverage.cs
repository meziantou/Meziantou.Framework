using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace SpecUpdate;

/// <summary>
/// Generates the WPT coverage group of the documentation (docs/WebPlatform/10-WptCoverage): an overview and a page per section. For each section of the
/// web-platform-tests, the testharness.js tests that run in a window or in a dedicated or shared worker and the reftests (from the manifest
/// of the pinned revision) and the crash tests, the tests that are run and pass (from the expectations), and why the other tests do not pass
/// (wpt-skip.json and wpt-reasons.json). The tentative tests (experimental features, not yet required by a specification), the reftests and
/// the crash tests are reported separately from the stable testharness.js tests. The overviews follow the hierarchy of the results
/// of wpt.fyi (the top-level directories, then the sections of css and html) and count the subtests as its default view does.
/// </summary>
internal static partial class WptCoverage
{
    /// <summary>The folder of the generated pages, relative to the root of the repository. The generator owns every file of this folder.</summary>
    public const string OutputDirectory = "docs/WebPlatform/10-WptCoverage";

    public const string IndexPath = "01-Overview.md";

    private const string FolderFileName = "_folder.yml";

    private const string Command = "dotnet run --project tools/Meziantou.Framework.WebPlatform.SpecUpdate -- wpt-coverage";

    /// <summary>
    /// The test files of the suites that the runner serves in a folder of the web-platform-tests (WptPaths.cs of the WPT
    /// project): the WebGPU conformance test suite at /webgpu/. They are not in the manifest of the web-platform-tests.
    /// </summary>
    private static readonly string[] MountedTests = ["webgpu/cts.https.html"];

    /// <summary>Generates the pages, by path relative to <see cref="OutputDirectory"/>.</summary>
    public static CoverageResult Generate(string manifestPath, string wptProjectDirectory, string commit)
    {
        HashSet<string> wptTests;
        HashSet<string> reftests;
        HashSet<string> crashtests;
        HashSet<string> manifestFiles;
        using (var manifest = WptManifest.Open(manifestPath))
        {
            manifestFiles = WptManifest.ReadAllFiles(manifest);
            wptTests = ReadTestharnessTests(manifest);
            // (the print reftests compare the pages of the printed documents)
            reftests = [.. WptManifest.ReadItems(manifest, "reftest").Keys, .. WptManifest.ReadItems(manifest, "print-reftest").Keys];
            crashtests = [.. WptManifest.ReadItems(manifest, "crashtest").Keys];
        }

        manifestFiles.UnionWith(MountedTests);
        wptTests.UnionWith(MountedTests);

        var (runTests, runReftests, runCrashtests) = ReadExpectations(Path.Combine(wptProjectDirectory, "expectations"));

        // The expectations of the files that are not in the manifest of the revision (tests moved or removed upstream since
        // they were recorded) are stale: the runner does not run them, so they are not counted
        var staleExpectations = runTests.Keys.Concat(runReftests.Keys).Concat(runCrashtests.Keys).Where(path => !manifestFiles.Contains(path)).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToList();
        foreach (var path in staleExpectations)
        {
            runTests.Remove(path);
            runReftests.Remove(path);
            runCrashtests.Remove(path);
        }

        // A few tests are not testharness.js tests for the manifest (e.g. the harness is inserted by document.write())
        wptTests.UnionWith(runTests.Keys);
        reftests.UnionWith(runReftests.Keys);
        reftests.ExceptWith(wptTests);
        crashtests.UnionWith(runCrashtests.Keys);
        crashtests.ExceptWith(wptTests);
        crashtests.ExceptWith(reftests);

        var invalidReasons = new List<string>();
        using var skipDocument = JsonDocument.Parse(File.ReadAllText(Path.Combine(wptProjectDirectory, "wpt-skip.json")));
        var skipped = new ReasonPatterns(ReadReasons(skipDocument.RootElement, "wpt-skip.json", invalidReasons));
        using var reasonsDocument = JsonDocument.Parse(File.ReadAllText(Path.Combine(wptProjectDirectory, "wpt-reasons.json")));
        var notRunReasons = new ReasonPatterns(ReadReasons(reasonsDocument.RootElement.GetProperty("notRun"), "wpt-reasons.json notRun", invalidReasons));
        var failingReasons = new ReasonPatterns(ReadReasons(reasonsDocument.RootElement.GetProperty("failing"), "wpt-reasons.json failing", invalidReasons));

        // The reasons of the failing reftests are separate from the ones of the testharness.js tests: a directory can share a
        // reason for its reftests (e.g. a painting feature) that does not apply to its testharness.js tests
        var failingReftestReasons = new ReasonPatterns(ReadReasons(reasonsDocument.RootElement.GetProperty("failingReftests"), "wpt-reasons.json failingReftests", invalidReasons));

        // The reasons of the crash tests that do not pass (an exception of the library or a timeout) are separate too
        var failingCrashtestReasons = new ReasonPatterns(ReadReasons(reasonsDocument.RootElement.GetProperty("failingCrashtests"), "wpt-reasons.json failingCrashtests", invalidReasons));

        var tests = new List<TestEntry>();
        AddTests(wptTests, runTests, failingReasons, TestKind.Testharness);
        AddTests(reftests, runReftests, failingReftestReasons, TestKind.Reftest);
        AddTests(crashtests, runCrashtests, failingCrashtestReasons, TestKind.Crashtest);
        tests.Sort((a, b) => string.CompareOrdinal(a.Path, b.Path));

        var browsers = WptBrowsers.Read(Path.Combine(wptProjectDirectory, WptBrowsers.FileName));
        var pages = new Writer(tests, commit, browsers).Write();
        var testPaths = tests.Select(t => t.Path).ToList();
        return new CoverageResult(
            pages,
            [.. tests.Where(t => !t.IsPassing && t.Reasons is null).Select(t => t.Path)],
            [.. notRunReasons.UnusedPatterns.Select(p => "notRun: " + p), .. failingReasons.UnusedPatterns.Select(p => "failing: " + p), .. failingReftestReasons.UnusedPatterns.Select(p => "failingReftests: " + p), .. failingCrashtestReasons.UnusedPatterns.Select(p => "failingCrashtests: " + p)],
            invalidReasons,
            staleExpectations,
            testPaths,
            [.. testPaths.Where(path => !browsers.Tests.ContainsKey(path) && !MountedTests.Contains(path, StringComparer.Ordinal))]);

        void AddTests(HashSet<string> paths, Dictionary<string, TestResult> results, ReasonPatterns failing, TestKind kind)
        {
            foreach (var path in paths.Where(p => p.Contains('/', StringComparison.Ordinal)))
            {
                // The tests of wpt-skip.json are not run, even when they have expectations
                if (skipped.Find(path) is { } skipReason)
                {
                    tests.Add(new TestEntry(path, Result: null, skipReason, kind));
                }
                else if (results.TryGetValue(path, out var result))
                {
                    tests.Add(new TestEntry(path, result, result.IsPassing ? null : failing.Find(path), kind));
                }
                else
                {
                    tests.Add(new TestEntry(path, Result: null, notRunReasons.Find(path), kind));
                }
            }
        }
    }

    /// <summary>
    /// The source files of the testharness.js tests that have a variant running in a window or in a dedicated or shared worker,
    /// or in a service worker for the tests of the service workers (the runner only runs the service worker variants of
    /// <c>service-workers/</c>), not only in a ShadowRealm.
    /// </summary>
    private static HashSet<string> ReadTestharnessTests(JsonDocument manifest)
    {
        var result = new HashSet<string>(StringComparer.Ordinal);
        foreach (var (path, variants) in WptManifest.ReadItems(manifest, "testharness"))
        {
            // The variants are [url or null, extras]
            if (variants.Exists(variant => variant[0].ValueKind is JsonValueKind.Null || IsCountedTestharnessUrl(path, variant[0].GetString()!)))
            {
                result.Add(path);
            }
        }

        return result;
    }

    /// <summary>
    /// Whether a variant of a testharness.js test is counted: it runs in a window or in a dedicated or shared worker, or in a
    /// service worker for the tests of <c>service-workers/</c>, not in a ShadowRealm.
    /// </summary>
    public static bool IsCountedTestharnessUrl(string path, string url) =>
        !ShadowRealmUrl().IsMatch(url) && (path.StartsWith("service-workers/", StringComparison.Ordinal) || !ServiceWorkerUrl().IsMatch(url));

    /// <summary>
    /// The results of the testharness.js tests, of the reftests and of the crash tests listed in the expectations, by source file
    /// (the variants of a file are merged). The result of a reftest (<c>{ "reftest": "FAIL" }</c>) is a test with one subtest,
    /// whose harness status is <c>OK</c> when the comparisons ran (<c>PASS</c> or <c>FAIL</c>). The result of a crash test
    /// (<c>{ "crashtest": "PASS" }</c>) is a test with one subtest, whose harness status is its status unless it passes.
    /// The subtests are also counted as the default view of wpt.fyi counts them (<see cref="TestResult.SubtestPasses"/>).
    /// </summary>
    private static (Dictionary<string, TestResult> Tests, Dictionary<string, TestResult> Reftests, Dictionary<string, TestResult> Crashtests) ReadExpectations(string expectationsDirectory)
    {
        var result = new Dictionary<string, TestResult>(StringComparer.Ordinal);
        var reftests = new Dictionary<string, TestResult>(StringComparer.Ordinal);
        var crashtests = new Dictionary<string, TestResult>(StringComparer.Ordinal);
        foreach (var file in Directory.EnumerateFiles(expectationsDirectory, "*.json").Order(StringComparer.Ordinal))
        {
            using var document = JsonDocument.Parse(File.ReadAllText(file));
            foreach (var test in document.RootElement.EnumerateObject())
            {
                var path = test.Name.Split('?', '#')[0];
                if (test.Value.TryGetProperty("crashtest", out var crashtestElement))
                {
                    var status = crashtestElement.GetString()!;
                    Merge(crashtests, path, new TestResult(1, status is "PASS" ? 0 : 1, status is "PASS" ? "OK" : status, status is "PASS" ? 1 : 0, 1));
                    continue;
                }

                if (test.Value.TryGetProperty("reftest", out var reftestElement))
                {
                    var status = reftestElement.GetString()!;
                    Merge(reftests, path, new TestResult(1, status is "PASS" ? 0 : 1, status is "PASS" or "FAIL" ? "OK" : status, status is "PASS" ? 1 : 0, 1));
                    continue;
                }

                var total = test.Value.GetProperty("total").GetInt32();
                var failures = test.Value.TryGetProperty("failures", out var failuresElement) ? failuresElement.EnumerateObject().Count() : 0;
                var harness = test.Value.TryGetProperty("harness", out var harnessElement) ? harnessElement.GetString()! : "OK";

                // wpt.fyi counts the subtests of a test, or its status as one subtest when it has none (that passes when the status is PASS, which a testharness.js test never has)
                Merge(result, path, total > 0 ? new TestResult(total, failures, harness, total - failures, total) : new TestResult(total, failures, harness, 0, 1));
            }
        }

        return (result, reftests, crashtests);

        static void Merge(Dictionary<string, TestResult> results, string path, TestResult variant)
        {
            results[path] = results.TryGetValue(path, out var previous)
                ? new TestResult(
                    previous.Total + variant.Total,
                    previous.Failures + variant.Failures,
                    previous.Harness is "OK" ? variant.Harness : previous.Harness,
                    previous.SubtestPasses + variant.SubtestPasses,
                    previous.SubtestTotal + variant.SubtestTotal)
                : variant;
        }
    }

    /// <summary>Reads the reasons of a pattern: an array of <c>{ "kind": "...", "features": [...], "description": "..." }</c>. The invalid reasons are added to <paramref name="errors"/>.</summary>
    private static Dictionary<string, IReadOnlyList<Reason>> ReadReasons(JsonElement element, string source, List<string> errors)
    {
        var result = new Dictionary<string, IReadOnlyList<Reason>>(StringComparer.Ordinal);
        foreach (var property in element.EnumerateObject())
        {
            var reasons = new List<Reason>();
            if (property.Value.ValueKind is not JsonValueKind.Array || property.Value.GetArrayLength() == 0)
            {
                errors.Add($"{source}: '{property.Name}': the value must be a non-empty array of reasons");
            }
            else
            {
                foreach (var item in property.Value.EnumerateArray())
                {
                    if (ReadReason(item) is { } error)
                    {
                        errors.Add($"{source}: '{property.Name}': {error}");
                    }
                    else
                    {
                        reasons.Add(new Reason(
                            item.GetProperty("kind").GetString()!,
                            item.TryGetProperty("features", out var features) ? [.. features.EnumerateArray().Select(f => f.GetString()!)] : [],
                            item.GetProperty("description").GetString()!));
                    }
                }
            }

            // The reasons are sorted by kind (in the order of the documentation), so the kinds and the descriptions are listed in a consistent order
            result[property.Name] = [.. reasons.OrderBy(r => Array.FindIndex(Kinds, k => k.Name == r.Kind))];
        }

        return result;

        // Returns the error of an invalid reason
        static string? ReadReason(JsonElement item)
        {
            if (item.ValueKind is not JsonValueKind.Object)
                return "a reason must be an object";

            if (item.EnumerateObject().Select(p => p.Name).FirstOrDefault(name => name is not ("kind" or "features" or "description")) is { } unknownProperty)
                return $"unknown property '{unknownProperty}'";

            if (!item.TryGetProperty("kind", out var kind) || kind.ValueKind is not JsonValueKind.String || !Kinds.Any(k => k.Name == kind.GetString()))
                return $"the kind must be one of {string.Join(", ", Kinds.Select(k => k.Name))}";

            if (kind.GetString() is RequiresKind)
            {
                if (!item.TryGetProperty("features", out var features) || features.ValueKind is not JsonValueKind.Array || features.GetArrayLength() == 0)
                    return $"a {RequiresKind} reason must have a non-empty 'features' array";

                if (features.EnumerateArray().FirstOrDefault(f => f.ValueKind is not JsonValueKind.String || !Features.Any(k => k.Name == f.GetString())) is { ValueKind: not JsonValueKind.Undefined } feature)
                    return $"unknown feature {feature.GetRawText()}, expected one of {string.Join(", ", Features.Select(f => f.Name))}";
            }
            else if (item.TryGetProperty("features", out _))
            {
                return $"only a {RequiresKind} reason has 'features'";
            }

            if (!item.TryGetProperty("description", out var description) || description.ValueKind is not JsonValueKind.String || string.IsNullOrWhiteSpace(description.GetString()))
                return "the description must be a non-empty string";

            return null;
        }
    }

    [GeneratedRegex(@"\.serviceworker(-module)?\.html", RegexOptions.CultureInvariant | RegexOptions.ExplicitCapture)]
    private static partial Regex ServiceWorkerUrl();

    [GeneratedRegex("shadowrealm", RegexOptions.CultureInvariant)]
    private static partial Regex ShadowRealmUrl();

    /// <summary>
    /// The generated files (by path relative to <see cref="OutputDirectory"/>), the non-passing tests that have no reason, the reason patterns that match no test,
    /// the errors of the invalid reasons, the stale expectations, the tests (passing, failing or disabled), and the ones that have no result of the
    /// browsers in <see cref="WptBrowsers.FileName"/>.
    /// </summary>
    internal sealed record CoverageResult(
        IReadOnlyDictionary<string, string> Pages,
        IReadOnlyList<string> MissingReasons,
        IReadOnlyList<string> UnusedReasons,
        IReadOnlyList<string> InvalidReasons,
        IReadOnlyList<string> StaleExpectations,
        IReadOnlyList<string> Tests,
        IReadOnlyList<string> MissingBrowserResults);

    private const string RequiresKind = "REQUIRES";

    /// <summary>The kinds of the reasons why a test does not pass, in the order of the documentation.</summary>
    private static readonly (string Name, string Description)[] Kinds =
    [
        ("BUG", "the implementation is broken"),
        ("TEST BUG", "the test is wrong: it does not match the specification"),
        ("JS ENGINE", "a limitation of the JavaScript engine (`Meziantou.Framework.JavaScriptEngine`) or of its integration with the library"),
        ("NOT IMPLEMENTED", "the feature is not implemented yet"),
        (RequiresKind, "the feature cannot be implemented, or the test cannot pass, until other features are implemented (listed in parentheses)"),
        ("TEST RUNNER", "the WPT runner cannot run the test: a `.py` handler of the WPT server or a feature of the test driver is not emulated"),
        ("OUT OF SCOPE", "the library will not support it"),
        ("FLAKY", "the test passes or fails randomly"),
        ("PERFORMANCE", "the test is too slow to be run by every build"),
    ];

    /// <summary>The features that a <see cref="RequiresKind"/> reason can list.</summary>
    private static readonly (string Name, string Description)[] Features =
    [
        ("animations", "CSS animations and transitions, Web Animations"),
        ("hardware", "devices and OS integration: sensors, cameras, screens, Bluetooth, USB"),
        ("media", "audio and video playback, media decoders and encoders"),
        ("service-workers", "service workers"),
        ("user-input", "user input: pointer, keyboard and wheel actions, user activation"),
        ("web-storage", "Web Storage (`localStorage`, `sessionStorage`)"),
        ("workers", "dedicated and shared workers"),
        ("worklets", "worklets"),
    ];

    /// <summary>A reason why a test does not pass. <see cref="Features"/> are the missing features of a <see cref="RequiresKind"/> reason.</summary>
    private sealed record Reason(string Kind, IReadOnlyList<string> Features, string Description);

    /// <summary>
    /// The result of a test (its variants merged). <see cref="SubtestPasses"/> and <see cref="SubtestTotal"/> count the subtests as the
    /// default view of <see href="https://wpt.fyi">wpt.fyi</see> does: the subtests of every variant, or one subtest for a variant
    /// that has none (a reftest, a crash test, or a testharness.js test whose harness did not report any subtest), which passes when
    /// its status is <c>PASS</c>.
    /// </summary>
    private sealed record TestResult(int Total, int Failures, string Harness, int SubtestPasses, int SubtestTotal)
    {
        public bool IsPassing => Harness is "OK" && Failures == 0;
    }

    /// <summary>A test of the manifest. <see cref="Result"/> is null when the test is not run (disabled).</summary>
    private sealed record TestEntry(string Path, TestResult? Result, IReadOnlyList<Reason>? Reasons, TestKind Kind)
    {
        /// <summary>
        /// Whether the test makes assertions that no specification requires yet (proposals, experimental features): its file
        /// name contains <c>.tentative.</c> or it is in a <c>tentative</c> directory (https://web-platform-tests.org/writing-tests/file-names.html).
        /// </summary>
        public bool IsTentative { get; } = Path.Contains(".tentative.", StringComparison.Ordinal) || Path.Split('/').SkipLast(1).Contains("tentative", StringComparer.Ordinal);

        /// <summary>The group of the test in the pages: the reftests and the crash tests are reported separately from the testharness.js tests (stable or tentative).</summary>
        public TestGroup Group => Kind switch
        {
            TestKind.Reftest => TestGroup.Reftest,
            TestKind.Crashtest => TestGroup.Crashtest,
            _ => IsTentative ? TestGroup.Tentative : TestGroup.Stable,
        };

        public bool IsDisabled => Result is null;

        public bool IsPassing => Result is { IsPassing: true };
    }

    private enum TestKind
    {
        Testharness,
        Reftest,
        Crashtest,
    }

    private enum TestGroup
    {
        Stable,
        Tentative,
        Reftest,
        Crashtest,
    }

    /// <summary>The reasons of wpt-skip.json and wpt-reasons.json: a pattern is a path, or a prefix followed by '*'. The longest matching pattern wins.</summary>
    private sealed class ReasonPatterns(Dictionary<string, IReadOnlyList<Reason>> reasons)
    {
        private readonly List<string> _patterns = [.. reasons.Keys.OrderByDescending(p => p.Length).ThenBy(p => p, StringComparer.Ordinal)];
        private readonly HashSet<string> _used = new(StringComparer.Ordinal);

        public IEnumerable<string> UnusedPatterns => _patterns.Where(p => !_used.Contains(p)).Order(StringComparer.Ordinal);

        public IReadOnlyList<Reason>? Find(string path)
        {
            foreach (var pattern in _patterns)
            {
                if (pattern.EndsWith('*', StringComparison.Ordinal) ? path.StartsWith(pattern[..^1], StringComparison.Ordinal) : path == pattern)
                {
                    _used.Add(pattern);
                    return reasons[pattern];
                }
            }

            return null;
        }
    }

    /// <summary>The passing subtests and the subtests of the tests that are run (counted as wpt.fyi does), and the tests that are not run.</summary>
    private sealed record Stats(int Passing, int Subtests, int Disabled)
    {
        public static Stats From(IEnumerable<TestEntry> tests)
        {
            int passing = 0, subtests = 0, disabled = 0;
            foreach (var test in tests)
            {
                if (test.Result is { } result)
                {
                    passing += result.SubtestPasses;
                    subtests += result.SubtestTotal;
                }
                else
                {
                    disabled++;
                }
            }

            return new Stats(passing, subtests, disabled);
        }
    }

    /// <summary>A row of the table of an overview: a directory, the page that gives its results, and its tests.</summary>
    private sealed record IndexRow(string Name, string Link, List<TestEntry> Tests);

    private sealed class Writer(List<TestEntry> tests, string commit, WptBrowsers.BrowserResults browsers)
    {
        private readonly Dictionary<string, string> _pages = new(StringComparer.Ordinal);

        public Dictionary<string, string> Write()
        {
            var sections = tests.GroupBy(t => GetSection(t.Path), StringComparer.Ordinal)
                .ToDictionary(g => g.Key, g => g.ToList(), StringComparer.Ordinal);

            // The overview lists the top-level directories of the test suite, as the root of wpt.fyi: a directory split in
            // sections (css, html) has its own overview, which lists its sections
            var topLevelRows = sections
                .GroupBy(s => GetTopLevelDirectory(s.Key), StringComparer.Ordinal)
                .Select(g => g.Any(s => s.Key.Contains('/', StringComparison.Ordinal))
                    ? new IndexRow(g.Key, GetIndexPath(g.Key), [.. g.SelectMany(s => s.Value)])
                    : new IndexRow(g.Key, GetPagePath(g.Key), g.Single().Value))
                .ToList();

            var output = new StringBuilder();
            void Line(string value = "") => output.Append(value).Append('\n');

            Line("---");
            Line("title: WPT coverage");
            Line("description: The pass rate of the web-platform-tests, the conformance test suite of the browsers, per directory.");
            Line("---");
            Line();
            Line($"<!-- Generated by '{Command}'. Do not edit. -->");
            Line();
            Line("The library is tested against the [web-platform-tests](https://github.com/web-platform-tests/wpt) (WPT), the conformance test suite shared by the browsers, " +
                $"at the revision [`{commit[..12]}`](https://github.com/web-platform-tests/wpt/tree/{commit}). This page gives the pass rate of each directory of the test suite, " +
                "with the same hierarchy and the same counts as the results of the browsers on [wpt.fyi](https://wpt.fyi/results/?label=master&label=experimental&aligned). " +
                "The directories `css` and `html` are split in sections, each of them with its own page. " +
                "The page of a section lists its tests, with the reason why each test that does not pass fails.");
            Line();
            Line("The tests are split in four groups:");
            Line();
            Line("- **Stable tests**: the testharness.js tests that are not marked as tentative: they test the behaviors defined by a specification (some of these specifications are still drafts or incubations). " +
                "They measure the conformance of the library.");
            Line("- **Tentative tests**: the testharness.js tests of the experimental features and of the proposed changes that no specification requires yet " +
                "(the [WPT convention](https://web-platform-tests.org/writing-tests/file-names.html): `.tentative.` in the file name or a `tentative` directory). " +
                "They may change or be removed, and browsers often do not pass them: they are reported separately and are not part of the stable coverage.");
            Line("- **Reftests**: the [reftests](https://web-platform-tests.org/writing-tests/reftests.html) (tentative ones included), which compare the rendering of a page with the rendering of its references, " +
                "and the [print reftests](https://web-platform-tests.org/writing-tests/print-reftests.html), which compare the pages of the printed documents: " +
                "they measure the layout, the pagination and the painting.");
            Line("- **Crash tests**: the [crash tests](https://web-platform-tests.org/writing-tests/crashtest.html) (tentative ones included), which pass when the page is loaded and rendered " +
                "without crashing or hanging: an exception of the library is a crash.");
            Line();
            Line("The tests are the testharness.js test files that run in a window or in a dedicated or shared worker (or in a service worker for the tests of `service-workers`), the reftests and the crash tests, according to the " +
                "[WPT manifest](https://github.com/web-platform-tests/wpt/releases) of the revision, and the other files that are run. " +
                "Visual tests, manual tests, WebDriver tests, the variants that run in a ShadowRealm, and the variants outside of `service-workers` that run in service workers are not counted: " +
                "the library has no ShadowRealm, and the service workers are only tested by the tests of `service-workers`. The columns:");
            Line();
            Line("- **Passing subtests** and **Subtests**: the subtests of the tests that are run, counted as the default view of wpt.fyi counts them: " +
                "the subtests of every variant of a test (a `.any.js` test has a variant per global, a test can have variants with different queries), " +
                "or one subtest for a variant that has none (a reftest, a crash test, or a testharness.js test whose harness reports no subtest), which passes when its status is `PASS`. " +
                "A subtest passes when its status is `PASS` with the JavaScript engine (`Meziantou.Framework.JavaScriptEngine`), a reftest when its rendering matches its references, and a crash test when it completes. " +
                "The number of subtests can differ from the ones of the browsers: some tests create their subtests at runtime, and a harness error stops a test before its last subtests.");
            Line("- **Disabled tests**: the test files that are not run: they are skipped, or the runner cannot run them. Their subtests are not counted. The page of the section gives the reason.");
            Line("- **Pass rate**: the passing subtests among the subtests of the tests that are run.");
            Line();
            Line("The pages of the sections list the test files: a test passes when the harness status of every variant is `OK` and all its subtests pass.");
            if (browsers.Revision is { } browsersRevision)
            {
                Line("Their **Passed by** column gives the browsers that pass every variant of the test on [wpt.fyi](https://wpt.fyi): " +
                    string.Join(", ", WptBrowsers.Browsers.Select(b => $"`{b.Letter}` {b.Name}")) + $", `none` when no browser passes it, and `{WptBrowsers.Unknown}` after the letter of a browser that does not run every variant of the test and passes the ones it runs. " +
                    $"The results are the ones of the first aligned runs of wpt.fyi after the revision of the tests, at the revision [`{browsersRevision[..Math.Min(12, browsersRevision.Length)]}`](https://github.com/web-platform-tests/wpt/tree/{browsersRevision}) " +
                    $"({string.Join(", ", browsers.Runs.Select(r => $"{WptBrowsers.Browsers.FirstOrDefault(b => b.Product == r.Product).Name ?? r.Product} {r.Version}"))}). " +
                    "A test that the browsers pass while its reason says that the test is wrong (`TEST BUG`) or that the library will not support it (`OUT OF SCOPE`) deserves a second look.");
            }

            Line();
            Line("The pages of the sections give, for each test that does not pass, the **Kind** and the **Description** of the reasons why it does not pass " +
                "(a test can have several reasons), and the **Failure reasons** section of each page (this one included) counts the test files that do not pass per kind and per feature. The kinds:");
            Line();
            foreach (var (name, description) in Kinds)
            {
                Line($"- **{(name is RequiresKind ? RequiresKind + "(features)" : name)}**: {description}.");
            }

            Line();
            Line("The features of `REQUIRES`:");
            Line();
            foreach (var (name, description) in Features)
            {
                Line($"- `{name}`: {description}.");
            }

            WriteIndexBody(Line, tests, topLevelRows);
            _pages[IndexPath] = output.ToString();

            foreach (var directory in topLevelRows.Where(row => row.Link == GetIndexPath(row.Name)))
            {
                WriteDirectoryIndex(directory.Name, [.. sections.Where(s => GetTopLevelDirectory(s.Key) == directory.Name).Select(s => new IndexRow(s.Key[(directory.Name.Length + 1)..], s.Key[(directory.Name.Length + 1)..] + ".md", s.Value))]);
            }

            foreach (var (section, sectionTests) in sections)
            {
                WriteSection(GetPagePath(section), section, sectionTests);
            }

            WriteFolderFiles();
            return _pages;
        }

        /// <summary>The overview of a directory split in sections (css, html): the counts of its sections, as its page on wpt.fyi.</summary>
        private void WriteDirectoryIndex(string directory, List<IndexRow> rows)
        {
            var output = new StringBuilder();
            void Line(string value = "") => output.Append(value).Append('\n');

            var directoryTests = rows.SelectMany(r => r.Tests).ToList();
            Line("---");
            Line("title: Overview");
            Line($"description: \"The pass rate of the web-platform-tests of {directory}, per section.\"");
            Line("---");
            Line();
            Line($"<!-- Generated by '{Command}'. Do not edit. -->");
            Line();
            Line($"[WPT coverage](../{IndexPath}) of the tests of [`{directory}`](https://github.com/web-platform-tests/wpt/tree/{commit}/{directory}) at the revision `{commit[..12]}`, per section " +
                $"(see their [results on wpt.fyi](https://wpt.fyi/results/{directory}?label=master&label=experimental&aligned)). " +
                $"The [overview](../{IndexPath}) defines the groups, the columns and the kinds of the failure reasons.");

            WriteIndexBody(Line, directoryTests, rows);
            _pages[GetIndexPath(directory)] = output.ToString();
        }

        /// <summary>The summary of the groups, the failure reasons, and a table of the directories per group.</summary>
        private void WriteIndexBody(Action<string> line, List<TestEntry> indexTests, List<IndexRow> rows)
        {
            line("");
            line("## Summary");
            line("");
            line("| Group | Passing subtests | Subtests | Disabled tests | Pass rate |");
            line("|---|--:|--:|--:|--:|");
            line(Row("[Stable](#stable-tests)", Stats.From(indexTests.Where(t => t.Group is TestGroup.Stable))));
            line(Row("[Tentative](#tentative-tests)", Stats.From(indexTests.Where(t => t.Group is TestGroup.Tentative))));
            line(Row("[Reftests](#reftests)", Stats.From(indexTests.Where(t => t.Group is TestGroup.Reftest))));
            line(Row("[Crash tests](#crash-tests)", Stats.From(indexTests.Where(t => t.Group is TestGroup.Crashtest))));
            line(Row("**All**", Stats.From(indexTests), bold: true));

            WriteFailureReasons(line, indexTests);

            WriteIndexTable(line, "Stable tests", rows, TestGroup.Stable);
            WriteIndexTable(line, "Tentative tests", rows, TestGroup.Tentative);
            WriteIndexTable(line, "Reftests", rows, TestGroup.Reftest);
            WriteIndexTable(line, "Crash tests", rows, TestGroup.Crashtest);
        }

        private static void WriteIndexTable(Action<string> line, string title, List<IndexRow> rows, TestGroup group)
        {
            var groupRows = rows
                .Select(r => (r.Name, r.Link, Tests: r.Tests.Where(t => t.Group == group).ToList()))
                .Where(r => r.Tests.Count > 0)
                .OrderBy(r => r.Name, StringComparer.OrdinalIgnoreCase)
                .ThenBy(r => r.Name, StringComparer.Ordinal)
                .ToList();
            if (groupRows.Count == 0)
                return;

            line("");
            line("## " + title);
            line("");
            line("| Directory | Passing subtests | Subtests | Disabled tests | Pass rate |");
            line("|---|--:|--:|--:|--:|");
            var anchor = group switch
            {
                TestGroup.Tentative => "#tentative-tests",
                TestGroup.Reftest => "#reftests",
                TestGroup.Crashtest => "#crash-tests",
                _ => "",
            };
            foreach (var (name, link, groupTests) in groupRows)
            {
                line(Row($"[`{name}`]({link}{anchor})", Stats.From(groupTests)));
            }

            line(Row($"**Total ({Number(groupRows.Count)} {(groupRows.Count == 1 ? "directory" : "directories")})**", Stats.From(groupRows.SelectMany(r => r.Tests)), bold: true));
        }

        /// <summary>
        /// Writes the number of tests that do not pass (failing or disabled) per kind of reason, and per feature for the
        /// <see cref="RequiresKind"/> reasons. A test with several reasons counts once per kind and once per feature.
        /// </summary>
        private void WriteFailureReasons(Action<string> line, IEnumerable<TestEntry> tests)
        {
            var failingTests = tests.Where(t => !t.IsPassing).ToList();
            if (failingTests.Count == 0)
                return;

            line("");
            line("## Failure reasons");
            line("");
            line("The tests that do not pass (failing or disabled), by kind of reason. A test with several reasons counts once per kind.");
            line("");
            foreach (var (kind, _) in Kinds)
            {
                var kindTests = failingTests.Where(t => t.Reasons is not null && t.Reasons.Any(r => r.Kind == kind)).ToList();
                if (kindTests.Count == 0)
                    continue;

                var passedByBrowsers = kindTests.Count(t => CountPassingBrowsers(t.Path) >= 2);
                line($"- **{kind}**: {Number(kindTests.Count)}" + (browsers.Revision is null ? "" : $" ({Number(passedByBrowsers)} passed by two browsers or more)"));
                if (kind is RequiresKind)
                {
                    foreach (var (feature, _) in Features)
                    {
                        var count = kindTests.Count(t => t.Reasons!.Any(r => r.Kind is RequiresKind && r.Features.Contains(feature, StringComparer.Ordinal)));
                        if (count > 0)
                        {
                            line($"  - `{feature}`: {Number(count)}");
                        }
                    }
                }
            }

            var missing = failingTests.Count(t => t.Reasons is null);
            if (missing > 0)
            {
                line($"- *No reason documented*: {Number(missing)}");
            }
        }

        private void WriteSection(string pagePath, string section, List<TestEntry> sectionTests)
        {
            var output = new StringBuilder();
            void Line(string value = "") => output.Append(value).Append('\n');

            var stableTests = sectionTests.Where(t => t.Group is TestGroup.Stable).ToList();
            var tentativeTests = sectionTests.Where(t => t.Group is TestGroup.Tentative).ToList();
            var reftests = sectionTests.Where(t => t.Group is TestGroup.Reftest).ToList();
            var crashtests = sectionTests.Where(t => t.Group is TestGroup.Crashtest).ToList();
            var indexLink = string.Concat(Enumerable.Repeat("../", pagePath.Count(c => c == '/'))) + IndexPath;
            var directory = GetTopLevelDirectory(section);
            var parentLink = section.Contains('/', StringComparison.Ordinal) ? $" (in [`{directory}`]({IndexPath}))" : "";
            Line("---");
            Line($"title: \"{section}\"");
            Line($"description: \"The results of the web-platform-tests of {section}, and why the tests that do not pass fail.\"");
            Line("---");
            Line();
            Line($"<!-- Generated by '{Command}'. Do not edit. -->");
            Line();
            Line($"[WPT coverage]({indexLink}) of the tests of [`{section}`](https://github.com/web-platform-tests/wpt/tree/{commit}/{section}){parentLink} " +
                $"at the revision `{commit[..12]}`. The tests link to their results in the browsers on [wpt.fyi](https://wpt.fyi). " +
                $"The [tentative tests]({indexLink}#tentative-tests) (experimental features), the [reftests]({indexLink}#reftests) and the [crash tests]({indexLink}#crash-tests) are listed separately from the stable tests.");
            Line();
            Line("| Group | Passing subtests | Subtests | Disabled tests | Pass rate |");
            Line("|---|--:|--:|--:|--:|");
            Line(Row(stableTests.Count > 0 ? "[Stable](#stable-tests)" : "Stable", Stats.From(stableTests)));
            Line(Row(tentativeTests.Count > 0 ? "[Tentative](#tentative-tests)" : "Tentative", Stats.From(tentativeTests)));
            Line(Row(reftests.Count > 0 ? "[Reftests](#reftests)" : "Reftests", Stats.From(reftests)));
            Line(Row(crashtests.Count > 0 ? "[Crash tests](#crash-tests)" : "Crash tests", Stats.From(crashtests)));
            Line(Row("**All**", Stats.From(sectionTests), bold: true));

            WriteFailureReasons(Line, sectionTests);

            WriteTestTable("Stable tests", stableTests, "Subtests");
            WriteTestTable("Tentative tests", tentativeTests, "Subtests");
            WriteTestTable("Reftests", reftests, "Variants");
            WriteTestTable("Crash tests", crashtests, "Variants");

            _pages[pagePath] = output.ToString();

            void WriteTestTable(string title, List<TestEntry> tableTests, string countColumn)
            {
                if (tableTests.Count == 0)
                    return;

                Line();
                Line("## " + title);
                Line();
                Line($"| Test | Result | {countColumn} | Passed by | Kind | Description |");
                Line("|---|---|--:|---|---|---|");
                foreach (var test in tableTests)
                {
                    var name = test.Path[(section.Length + 1)..];
                    var subtests = test.Result is { } result ? $"{Number(result.SubtestPasses)} / {Number(result.SubtestTotal)}" : "–";
                    var (kind, description) = test.IsPassing ? ("", "")
                        : test.Reasons is null ? ("", "*No reason documented*")
                        : (FormatKinds(test.Reasons), Escape(string.Join("; ", test.Reasons.Select(r => r.Description))));
                    var browserResult = FormatBrowsers(test.Path);
                    Line($"| [`{Escape(name)}`](https://wpt.fyi/results/{test.Path}) | {GetResult(test)} | {subtests} | {browserResult} | {kind} | {description} |");
                }
            }
        }

        /// <summary>The number of browsers that pass a test, or -1 when the browsers have no result for it.</summary>
        private int CountPassingBrowsers(string path) => browsers.Tests.TryGetValue(path, out var result)
            ? result.Count(c => c is not (WptBrowsers.Failing or WptBrowsers.Unknown))
            : -1;

        /// <summary>
        /// The browsers that pass a test (<c>CF</c>), <c>none</c>, or empty when the browsers have no result for it (or do not run
        /// it). The letter of a browser that does not run every variant of the test is followed by <see cref="WptBrowsers.Unknown"/>.
        /// </summary>
        private string FormatBrowsers(string path)
        {
            if (!browsers.Tests.TryGetValue(path, out var result) || result.Length != WptBrowsers.Browsers.Length || result.All(c => c is WptBrowsers.Unknown))
                return "";

            var tokens = new List<string>();
            for (var i = 0; i < result.Length; i++)
            {
                if (result[i] is WptBrowsers.Unknown)
                {
                    tokens.Add(WptBrowsers.Browsers[i].Letter + WptBrowsers.Unknown.ToString());
                }
                else if (result[i] is not WptBrowsers.Failing)
                {
                    tokens.Add(WptBrowsers.Browsers[i].Letter.ToString());
                }
            }

            return tokens.Count == 0 ? "none" : string.Concat(tokens);
        }

        /// <summary>
        /// Every folder of the documentation has a _folder.yml file that gives its title: the generated group, and the
        /// folders of the sections that are split in subsections (css, html).
        /// </summary>
        private void WriteFolderFiles()
        {
            _pages[FolderFileName] =
                "title: WPT coverage\n" +
                "description: The results of the web-platform-tests, the conformance test suite of the browsers, and why the tests that do not pass fail.\n";

            var folders = _pages.Keys
                .Where(path => path.Contains('/', StringComparison.Ordinal))
                .Select(path => path[..path.LastIndexOf('/', StringComparison.Ordinal)])
                .Distinct(StringComparer.Ordinal)
                .ToList();
            foreach (var folder in folders)
            {
                _pages[folder + "/" + FolderFileName] =
                    $"title: \"{folder}\"\n" +
                    $"description: \"The results of the web-platform-tests of the sections of {folder}.\"\n";
            }
        }

        // The pages of the sections keep the names of the WPT directories, so they are not numbered as the other pages of the documentation
        private static string GetPagePath(string section) => section + ".md";

        /// <summary>The overview of a directory split in sections (css, html).</summary>
        private static string GetIndexPath(string directory) => directory + "/" + IndexPath;

        private static string GetTopLevelDirectory(string section) => section.Split('/')[0];

        /// <summary>The section of a test: its top-level directory, or its first two directories for css and html (as the expectation files).</summary>
        private static string GetSection(string path)
        {
            var segments = path.Split('/');
            return segments[0] is "css" or "html" && segments.Length > 2 ? segments[0] + "/" + segments[1] : segments[0];
        }

        /// <summary>The distinct kinds of the reasons, the <see cref="RequiresKind"/> reasons being merged in <c>REQUIRES(feature1, feature2)</c>.</summary>
        private static string FormatKinds(IReadOnlyList<Reason> reasons) => string.Join(", ", reasons.GroupBy(r => r.Kind, StringComparer.Ordinal).Select(g =>
            g.Key is RequiresKind ? $"{RequiresKind}({string.Join(", ", g.SelectMany(r => r.Features).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal))})" : g.Key));

        private static string GetResult(TestEntry test) => test.Result switch
        {
            null => "Disabled",
            { IsPassing: true } => "Pass",
            { Harness: "OK" } => "Fail",
            { Harness: "TIMEOUT" } => "Timeout",
            { Harness: "ERROR" } => "Error",
            { Harness: "PRECONDITION_FAILED" } => "Precondition failed",
            { Harness: var harness } => harness,
        };

        private static string Row(string name, Stats stats, bool bold = false)
        {
            string[] values = [Number(stats.Passing), Number(stats.Subtests), Number(stats.Disabled), PassRate(stats)];
            return $"| {name} | " + string.Join(" | ", values.Select(v => bold ? "**" + v + "**" : v)) + " |";
        }

        private static string Escape(string value) => value.Replace("|", "\\|", StringComparison.Ordinal).Replace("\n", " ", StringComparison.Ordinal);

        private static string Number(int value) => value.ToString("N0", CultureInfo.InvariantCulture);

        private static string PassRate(Stats stats) => Percent(stats.Passing, stats.Subtests);

        // A ratio is rounded to an integer, except when it would hide that it is not 0% or 100%
        private static string Percent(int value, int total)
        {
            if (total == 0)
                return "–";

            var ratio = 100.0 * value / total;
            if (value != 0 && ratio < 1)
                return ratio < 0.1 ? "<0.1%" : ratio.ToString("0.0", CultureInfo.InvariantCulture) + "%";

            if (value != total && ratio >= 99.5)
                return (Math.Floor(ratio * 10) / 10).ToString("0.0", CultureInfo.InvariantCulture) + "%";

            return ratio.ToString("0", CultureInfo.InvariantCulture) + "%";
        }
    }
}
