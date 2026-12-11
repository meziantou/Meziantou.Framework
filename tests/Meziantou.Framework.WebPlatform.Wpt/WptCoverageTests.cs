using System.IO.Compression;
using SpecUpdate;

namespace Meziantou.Framework.WebPlatform.Wpt;

/// <summary>
/// The counts of the WPT coverage pages (tools/Meziantou.Framework.WebPlatform.SpecUpdate/WptCoverage.cs), computed from a small
/// manifest and small expectations: the subtests are counted as the default view of wpt.fyi counts them, and the overviews follow
/// its hierarchy.
/// </summary>
public sealed class WptCoverageTests : IDisposable
{
    private const string Commit = "0123456789abcdef0123456789abcdef01234567";

    private readonly DirectoryInfo _directory = Directory.CreateTempSubdirectory("wpt-coverage-");

    public void Dispose() => _directory.Delete(recursive: true);

    [Fact]
    public void CountsTheSubtestsOfEveryVariant()
    {
        var pages = Generate();

        // a/zero.any.js: the window variant has no subtest (0 / 1), the worker variant passes 2 of its 3 subtests
        Assert.Contains("| [`zero.any.js`](https://wpt.fyi/results/a/zero.any.js) | Fail | 2 / 4 |", pages["a.md"], StringComparison.Ordinal);

        // css/x/t.html: a harness timeout does not change the count of the subtests
        Assert.Contains("| [`t.html`](https://wpt.fyi/results/css/x/t.html) | Timeout | 4 / 5 |", pages["css/x.md"], StringComparison.Ordinal);
    }

    [Fact]
    public void CountsAReftestOrACrashTestVariantAsOneSubtest()
    {
        var pages = Generate();

        Assert.Contains("| [`ref.html`](https://wpt.fyi/results/a/ref.html) | Fail | 1 / 2 |", pages["a.md"], StringComparison.Ordinal);
        Assert.Contains("| [`crash.html`](https://wpt.fyi/results/a/crash.html) | Pass | 1 / 1 |", pages["a.md"], StringComparison.Ordinal);
    }

    [Fact]
    public void CountsTheDisabledTestsApartFromTheSubtests()
    {
        var pages = Generate();

        Assert.Contains("| [`disabled.html`](https://wpt.fyi/results/a/disabled.html) | Disabled | – |", pages["a.md"], StringComparison.Ordinal);
        Assert.Contains("| [Stable](#stable-tests) | 2 | 4 | 1 | 50% |", pages["a.md"], StringComparison.Ordinal);
    }

    [Fact]
    public void SummarizesTheGroups()
    {
        var overview = Generate()["01-Overview.md"];

        Assert.Contains("| [Stable](#stable-tests) | 6 | 9 | 2 | 67% |", overview, StringComparison.Ordinal);
        Assert.Contains("| [Tentative](#tentative-tests) | 2 | 2 | 0 | 100% |", overview, StringComparison.Ordinal);
        Assert.Contains("| [Reftests](#reftests) | 1 | 2 | 0 | 50% |", overview, StringComparison.Ordinal);
        Assert.Contains("| [Crash tests](#crash-tests) | 1 | 1 | 0 | 100% |", overview, StringComparison.Ordinal);
        Assert.Contains("| **All** | **10** | **14** | **2** | **71%** |", overview, StringComparison.Ordinal);
    }

    [Fact]
    public void FollowsTheHierarchyOfWptFyi()
    {
        var pages = Generate();

        // The overview lists the top-level directories: css is one row that links to its own overview, which lists its sections
        Assert.Contains("| [`a`](a.md) | 2 | 4 | 1 | 50% |", pages["01-Overview.md"], StringComparison.Ordinal);
        Assert.Contains("| [`css`](css/01-Overview.md) | 4 | 5 | 0 | 80% |", pages["01-Overview.md"], StringComparison.Ordinal);
        Assert.DoesNotContain("css/x.md", pages["01-Overview.md"], StringComparison.Ordinal);
        Assert.Contains("| [`x`](x.md) | 4 | 5 | 0 | 80% |", pages["css/01-Overview.md"], StringComparison.Ordinal);
        Assert.Contains("[`css`](01-Overview.md)", pages["css/x.md"], StringComparison.Ordinal);
    }

    private IReadOnlyDictionary<string, string> Generate()
    {
        var manifestPath = Path.Combine(_directory.FullName, "MANIFEST.json.gz");
        using (var stream = new GZipStream(File.Create(manifestPath), CompressionLevel.Fastest))
        using (var writer = new StreamWriter(stream))
        {
            writer.Write("""
                {
                  "items": {
                    "testharness": {
                      "a": {
                        "zero.any.js": ["h", ["/a/zero.any.html", {}], ["/a/zero.any.worker.html", {}]],
                        "disabled.html": ["h", [null, {}]],
                        "tentative": { "t.html": ["h", [null, {}]] }
                      },
                      "css": { "x": { "t.html": ["h", [null, {}]] } }
                    },
                    "reftest": {
                      "a": { "ref.html": ["h", ["/a/ref.html?1", [["/a/ref-ref.html", "=="]], {}], ["/a/ref.html?2", [["/a/ref-ref.html", "=="]], {}]] }
                    },
                    "crashtest": {
                      "a": { "crash.html": ["h", [null, {}]] }
                    }
                  }
                }
                """);
        }

        var expectations = Directory.CreateDirectory(Path.Combine(_directory.FullName, "expectations"));
        File.WriteAllText(Path.Combine(expectations.FullName, "a.json"), """
            {
              "a/zero.any.js": { "total": 0 },
              "a/zero.any.js#dedicatedworker": { "total": 3, "failures": { "x": "FAIL" } },
              "a/tentative/t.html": { "total": 2 },
              "a/ref.html?1": { "reftest": "PASS" },
              "a/ref.html?2": { "reftest": "FAIL" },
              "a/crash.html": { "crashtest": "PASS" }
            }
            """);
        File.WriteAllText(Path.Combine(expectations.FullName, "css.json"), """
            {
              "css/x/t.html": { "harness": "TIMEOUT", "total": 5, "failures": { "a": "TIMEOUT" } }
            }
            """);
        File.WriteAllText(Path.Combine(_directory.FullName, "wpt-skip.json"), "{}");
        File.WriteAllText(Path.Combine(_directory.FullName, "wpt-reasons.json"), """
            {
              "notRun": {
                "a/disabled.html": [{ "kind": "NOT IMPLEMENTED", "description": "not run" }],
                "webgpu/cts.https.html": [{ "kind": "NOT IMPLEMENTED", "description": "always listed by the generator" }]
              },
              "failing": {
                "a/zero.any.js": [{ "kind": "BUG", "description": "fails" }],
                "css/x/t.html": [{ "kind": "BUG", "description": "times out" }]
              },
              "failingReftests": { "a/ref.html": [{ "kind": "BUG", "description": "differs" }] },
              "failingCrashtests": {}
            }
            """);

        var result = WptCoverage.Generate(manifestPath, _directory.FullName, Commit);
        Assert.Empty(result.MissingReasons);
        Assert.Empty(result.InvalidReasons);
        Assert.Empty(result.UnusedReasons);
        return result.Pages;
    }
}
