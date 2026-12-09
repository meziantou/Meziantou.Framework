using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
using Meziantou.Framework.TestCorpus;
using SpecUpdate;

// Keeps the specification inputs (tests/Meziantou.Framework.WebPlatform.SpecData/) and the external test suites (tests/Meziantou.Framework.WebPlatform.External/) up to date.
//
//   SpecUpdate update        Resolve the latest revision of every source (or of the given sources, --except to exclude some), download spec data and rewrite tests/Meziantou.Framework.WebPlatform.SpecData/versions.json
//   SpecUpdate fetch-tests [--publish] [--mirror <repository>]
//                            Materialize tests/Meziantou.Framework.WebPlatform.External/* at the revisions pinned in tests/Meziantou.Framework.WebPlatform.SpecData/versions.json and the paths of tests/Meziantou.Framework.WebPlatform.SpecData/sources.json
//   SpecUpdate verify        Check that tests/Meziantou.Framework.WebPlatform.SpecData/ matches the checksums recorded in tests/Meziantou.Framework.WebPlatform.SpecData/versions.json
//   SpecUpdate wpt-compare <baseline.jsonl> <candidate.jsonl> [--allowed <file>]
//                            Compare two WPT_REPORT files (e.g. of two commits): the regressions,
//                            the improvements and the duration ratio; fails on a regression not listed in the allowed file
//                            (one test id per line, a trailing * matches a prefix, # starts a comment; or a JSON object
//                            whose keys are the test ids and whose values are the reasons, e.g. engine-parity-exceptions.json)
//   SpecUpdate wpt-coverage  Generate docs/WebPlatform/10-WptCoverage/ from the WPT manifest, the expectations, the reasons and the results of the browsers (--check: fail if they are outdated or a reason is missing)
//   SpecUpdate wpt-browsers  Download the results of Chrome, Firefox and Safari on wpt.fyi nearest to the pinned WPT revision and rewrite tests/Meziantou.Framework.WebPlatform.Wpt/wpt-browsers.json

var root = FindRepositoryRoot();
var specDataDirectory = Path.Combine(root, "tests", "Meziantou.Framework.WebPlatform.SpecData");
var versionsPath = Path.Combine(specDataDirectory, "versions.json");
var sourcesPath = Path.Combine(specDataDirectory, "sources.json");

// The downloads (git and HTTP) are retried on transient errors (e.g. "Empty reply from server"), waiting 2, 4, 8 and 16 seconds
const int MaxDownloadAttempts = 5;

var command = args.Length > 0 ? args[0] : "help";
switch (command)
{
    case "update":
        await UpdateAsync(args.Skip(1).ToArray());
        return 0;
    case "fetch-tests":
        return await FetchTestsAsync(args[1..]);
    case "verify":
        return Verify() ? 0 : 1;
    case "wpt-coverage":
        return await GenerateWptCoverageAsync(check: args.Contains("--check", StringComparer.Ordinal)) ? 0 : 1;
    case "wpt-browsers":
        await UpdateWptBrowsersAsync();
        return 0;
    case "wpt-compare" when args.Length >= 3:
    {
        var allowedIndex = Array.IndexOf(args, "--allowed");
        var allowed = allowedIndex > 0 && allowedIndex + 1 < args.Length ? WptCompare.ReadAllowedRegressions(args[allowedIndex + 1]) : [];
        return WptCompare.Compare(args[1], args[2], allowed, Console.Out) ? 0 : 1;
    }

    default:
        Console.WriteLine("Usage: SpecUpdate <update [source...] [--except source...]|fetch-tests [--publish] [--mirror <repository>]|verify|wpt-compare <baseline.jsonl> <candidate.jsonl> [--allowed <file>]|wpt-coverage [--check]|wpt-browsers>");
        return command == "help" ? 0 : 1;
}

async Task UpdateAsync(string[] arguments)
{
    // update [source...] [--except source...]: the given sources (all by default), except the excluded ones
    var exceptIndex = Array.IndexOf(arguments, "--except");
    var onlySources = exceptIndex < 0 ? arguments : arguments[..exceptIndex];
    var excludedSources = exceptIndex < 0 ? [] : arguments[(exceptIndex + 1)..];
    var sources = LoadSources();
    var versions = File.Exists(versionsPath) ? JsonNode.Parse(File.ReadAllText(versionsPath))!.AsObject() : [];

    using var http = CreateHttpClient();
    var token = Environment.GetEnvironmentVariable("GITHUB_TOKEN") ?? TryRun("gh", "auth token");
    if (!string.IsNullOrWhiteSpace(token))
    {
        http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token.Trim());
    }

    foreach (var (name, sourceNode) in sources)
    {
        if ((onlySources.Length > 0 && !onlySources.Contains(name, StringComparer.Ordinal)) || excludedSources.Contains(name, StringComparer.Ordinal))
            continue;

        var source = sourceNode!.AsObject();
        var kind = (string)source["kind"]!;
        Console.WriteLine($"Updating {name} ({kind})");
        var entry = new JsonObject { ["kind"] = kind };
        switch (kind)
        {
            case "github-files":
            {
                // Files copied into tests/Meziantou.Framework.WebPlatform.SpecData/<name>/ from a GitHub repository at a resolved commit.
                var repo = (string)source["repo"]!;
                var commit = await ResolveCommitAsync(http, repo, (string)source["ref"]!);
                var targetDirectory = Path.Combine(specDataDirectory, name);
                RecreateDirectory(targetDirectory);
                SparseCheckout(repo, commit, source["paths"]!.AsArray().Select(p => (string)p!).ToArray(), checkoutDirectory =>
                {
                    foreach (var path in source["paths"]!.AsArray().Select(p => (string)p!))
                    {
                        foreach (var match in ExpandPattern(checkoutDirectory, path))
                        {
                            CopyPath(Path.Combine(checkoutDirectory, match), Path.Combine(targetDirectory, match));
                        }
                    }
                });

                entry["repo"] = repo;
                entry["ref"] = (string)source["ref"]!;
                entry["commit"] = commit;
                entry["files"] = ComputeChecksums(targetDirectory);
                break;
            }

            case "url-files":
            {
                // Files downloaded from stable URLs. The version is extracted from the file header when available.
                var targetDirectory = Path.Combine(specDataDirectory, name);
                RecreateDirectory(targetDirectory);
                var urls = new JsonObject();
                foreach (var (fileName, urlNode) in source["files"]!.AsObject())
                {
                    var url = (string)urlNode!;
                    var content = await RetryHttpAsync(() => http.GetByteArrayAsync(new Uri(url)));
                    var path = Path.Combine(targetDirectory, fileName);
                    Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                    await File.WriteAllBytesAsync(path, content);
                    urls[fileName] = url;
                }

                entry["urls"] = urls;
                entry["downloaded"] = DateTimeOffset.UtcNow.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
                entry["files"] = ComputeChecksums(targetDirectory);
                break;
            }

            case "github-test-suite":
            {
                // Test suites are only pinned here; `fetch-tests` materializes them under tests/Meziantou.Framework.WebPlatform.External/.
                var repo = (string)source["repo"]!;
                entry["repo"] = repo;
                entry["ref"] = (string)source["ref"]!;
                if (source["manifest"]?.GetValue<bool>() is true)
                {
                    // The commit of the latest release of the repository, which provides the manifest of the test suite
                    // (MANIFEST-<commit>.json.gz, published a few minutes after a pull request is merged into the ref).
                    var (commit, manifest) = await ResolveManifestReleaseAsync(http, repo);
                    entry["commit"] = commit;
                    entry["manifest"] = manifest;
                }
                else
                {
                    entry["commit"] = await ResolveCommitAsync(http, repo, (string)source["ref"]!);
                }

                break;
            }

            default:
                throw new InvalidOperationException($"Unknown source kind '{kind}'");
        }

        versions[name] = entry;
    }

    File.WriteAllText(versionsPath, versions.ToJsonString(new JsonSerializerOptions { WriteIndented = true, Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping, RespectNullableAnnotations = true, RespectRequiredConstructorParameters = true }) + "\n");
    Console.WriteLine($"Wrote {versionsPath}");
}

// fetch-tests [--publish] [--mirror <owner/name|url|path>]: the test suites are fetched from their snapshots in the mirror
// repository of eng/webplatform/corpus.mirror.json, else from upstream, with a warning (tools/Meziantou.Framework.TestCorpus/readme.md).
// --publish fetches the ones that the mirror has no snapshot of from upstream, pushes their snapshots and writes corpus.mirror.json;
// --mirror uses another mirror repository (a fork, or a local repository to test the mirror).
async Task<int> FetchTestsAsync(string[] arguments)
{
    var publish = false;
    string? mirrorOverride = null;
    for (var i = 0; i < arguments.Length; i++)
    {
        switch (arguments[i])
        {
            case "--publish":
                publish = true;
                break;

            case "--mirror" when i + 1 < arguments.Length:
                mirrorOverride = arguments[++i];
                break;

            default:
                Console.Error.WriteLine($"Unknown argument '{arguments[i]}'. Usage: SpecUpdate fetch-tests [--publish] [--mirror <owner/name|url|path>]");
                return 1;
        }
    }

    var sources = LoadSources();
    var versions = JsonNode.Parse(File.ReadAllText(versionsPath))!.AsObject();
    var mirror = CorpusMirror.Load(Path.Combine(root, "eng", "webplatform", "corpus.mirror.json"), "dotnet run --project tools/Meziantou.Framework.WebPlatform.SpecUpdate -- fetch-tests --publish", mirrorOverride);
    var testSuites = new List<string>();
    foreach (var (name, entryNode) in versions)
    {
        var entry = entryNode!.AsObject();
        if ((string)entry["kind"]! != "github-test-suite")
            continue;

        // The commit is pinned in versions.json, the paths are read from sources.json, so adding a path does not change the pin
        var repo = (string)entry["repo"]!;
        var commit = (string)entry["commit"]!;
        var paths = (sources[name]?["paths"] ?? throw new InvalidOperationException($"tests/Meziantou.Framework.WebPlatform.SpecData/sources.json has no paths for '{name}'")).AsArray().Select(p => (string)p!).ToArray();
        var manifestUrl = (string?)entry["manifest"];
        var target = Path.Combine(root, "tests", "Meziantou.Framework.WebPlatform.External", name);
        var upstream = CorpusSource.Upstream(repo, commit);
        string[] pin = [$"{repo}@{commit}", .. paths];
        testSuites.Add(name);

        // New directory, or a directory materialized by a previous version of this tool (a copy of the files)
        SparseClone.Initialize(target, upstream.Url, excludes: ["/MANIFEST.json.gz"]);
        var publishSuite = publish && !mirror.HasSnapshot(name, pin);
        IReadOnlyList<CorpusSource> testSuiteSources = !publishSuite && mirror.GetSource(name, pin) is { } snapshot ? [snapshot, upstream] : [upstream];

        // The manifest lists every test of the suite, including the directories that are not checked out. It is the one of the
        // pinned commit: the manifest of another commit is deleted first, so an interrupted update cannot keep it. The
        // snapshot of the suite has the manifest of its commit.
        var manifestPath = Path.Combine(target, "MANIFEST.json.gz");
        var head = SparseClone.GetHead(target);
        if (manifestUrl is not null && !testSuiteSources.Any(source => source.Commit == head))
        {
            File.Delete(manifestPath);
        }

        await SyncTestSuiteAsync(target, commit, paths, testSuiteSources, manifestUrl);
        if (publishSuite)
        {
            var message = SparseClone.GetSnapshotMessage(repo, commit, paths) + (manifestUrl is null ? "" : $"\nMANIFEST.json.gz: {manifestUrl}\n");
            mirror.Publish(target, name, pin, SparseClone.CreateSnapshot(target, message, manifestUrl is null ? [] : ["MANIFEST.json.gz"]));
        }
    }

    if (publish)
    {
        mirror.Retain(testSuites);
        mirror.Save();
    }

    return 0;
}

// Updates the sparse checkout of a test suite (tests/Meziantou.Framework.WebPlatform.External/<name>) to the commit and the paths. The directory is a
// shallow, blob-less clone, so changing the commit or the paths only downloads the files that changed. The symbolic links
// are not materialized: they are excluded from the sparse checkout. The references of the reftests of the paths are
// checked out with them (e.g. the green squares of css/reference): they are read from the manifest of the suite, which
// is downloaded once the commit is checked out (a snapshot has the manifest, the references and no symbolic link).
static async Task SyncTestSuiteAsync(string target, string commit, string[] paths, IReadOnlyList<CorpusSource> sources, string? manifestUrl)
{
    var manifestPath = Path.Combine(target, "MANIFEST.json.gz");
    var references = manifestUrl is not null && File.Exists(manifestPath) ? GetReferences(target, manifestPath, paths) : [];
    var stampPath = Path.Combine(target, ".git", "specupdate-stamp");
    if ((manifestUrl is null || File.Exists(manifestPath)) && File.Exists(stampPath) && File.ReadAllText(stampPath) == GetStamp(commit, paths, references))
    {
        Console.WriteLine($"{Path.GetFileName(target)} is up to date ({commit})");
        return;
    }

    var source = SparseClone.Checkout(target, sources, source => source.IsSnapshot ? SparseClone.AllFiles : GetPatterns(target, source.Commit, paths, references));
    if (manifestUrl is not null)
    {
        await EnsureManifestAsync(target, manifestUrl);
        var checkedOutReferences = references;
        references = GetReferences(target, manifestPath, paths);
        if (!source.IsSnapshot && !references.SequenceEqual(checkedOutReferences, StringComparer.Ordinal))
        {
            SparseClone.Reapply(target, GetPatterns(target, source.Commit, paths, references));
        }
    }

    foreach (var path in paths)
    {
        if (!path.Contains('*', StringComparison.Ordinal) && !Path.Exists(Path.Combine(target, path)))
            throw new InvalidOperationException($"'{path}' does not exist in {source.Name} at {source.Commit}");
    }

    File.WriteAllText(stampPath, GetStamp(commit, paths, references));

    static string GetStamp(string commit, string[] paths, string[] references) => commit + "\n" + string.Join('\n', paths.Concat(references));

    static string[] GetReferences(string target, string manifestPath, string[] paths)
    {
        string[] references = [.. WptManifest.GetReferencesOutsideOfPaths(manifestPath, paths)];
        if (references.Length > 0)
        {
            Console.WriteLine($"{Path.GetFileName(target)}: {references.Length} references of the reftests outside of the paths");
        }

        return references;
    }

    static IEnumerable<string> GetPatterns(string target, string commit, string[] paths, string[] references)
    {
        var symbolicLinks = RunWithOutput("git", $"-C \"{target}\" ls-tree -r -z --full-tree {commit}")
            .Split('\0', StringSplitOptions.RemoveEmptyEntries)
            .Where(line => line.StartsWith("120000 ", StringComparison.Ordinal))
            .Select(line => line[(line.IndexOf('\t', StringComparison.Ordinal) + 1)..]);
        return paths.Select(p => "/" + p.TrimStart('/')).Concat(references.Select(p => "/" + EscapeSparsePattern(p))).Concat(symbolicLinks.Select(p => "!/" + EscapeSparsePattern(p)));
    }
}

// Escapes the special characters of a path in a sparse checkout pattern (gitignore syntax)
static string EscapeSparsePattern(string path)
{
    var builder = new System.Text.StringBuilder(path.Length);
    foreach (var c in path)
    {
        if (c is '\\' or '*' or '?' or '[' or '!' or '#' or ' ')
        {
            builder.Append('\\');
        }

        builder.Append(c);
    }

    return builder.ToString();
}

// Downloads the manifest of a test suite (MANIFEST.json.gz) next to its files. fetch-tests deletes it when the pinned
// commit changes, so an existing manifest is the one of the commit.
static async Task<string> EnsureManifestAsync(string testSuiteDirectory, string url)
{
    var path = Path.Combine(testSuiteDirectory, "MANIFEST.json.gz");
    if (!File.Exists(path))
    {
        Console.WriteLine($"Downloading {url}");
        using var http = CreateHttpClient();
        var content = await RetryHttpAsync(() => http.GetByteArrayAsync(new Uri(url)));
        Directory.CreateDirectory(testSuiteDirectory);
        await File.WriteAllBytesAsync(path, content);
    }

    return path;
}

async Task UpdateWptBrowsersAsync()
{
    var versions = JsonNode.Parse(File.ReadAllText(versionsPath))!.AsObject();
    var entry = versions["wpt"]!.AsObject();
    var commit = (string)entry["commit"]!;
    var manifestUrl = (string?)entry["manifest"] ?? throw new InvalidOperationException("tests/Meziantou.Framework.WebPlatform.SpecData/versions.json has no manifest for wpt. Run 'SpecUpdate update wpt'.");
    var manifestPath = await EnsureManifestAsync(Path.Combine(root, "tests", "Meziantou.Framework.WebPlatform.External", "wpt"), manifestUrl);

    // The token of GitHub is only sent to GitHub, not to wpt.fyi
    using var github = CreateHttpClient();
    var token = Environment.GetEnvironmentVariable("GITHUB_TOKEN") ?? TryRun("gh", "auth token");
    if (!string.IsNullOrWhiteSpace(token))
    {
        github.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token.Trim());
    }

    var commitJson = JsonNode.Parse(await RetryHttpAsync(() => github.GetStringAsync(new Uri($"https://api.github.com/repos/web-platform-tests/wpt/commits/{commit}"))))!;
    var commitDate = DateTimeOffset.Parse((string)commitJson["commit"]!["committer"]!["date"]!, CultureInfo.InvariantCulture);

    // The results are only read for the tests that the library does not pass
    var wptProjectDirectory = Path.Combine(root, "tests", "Meziantou.Framework.WebPlatform.Wpt");
    var tests = WptCoverage.Generate(manifestPath, wptProjectDirectory, commit).NonPassingTests.ToHashSet(StringComparer.Ordinal);

    using var http = CreateHttpClient();
    http.Timeout = TimeSpan.FromMinutes(5);
    var content = await WptBrowsers.CreateAsync(http, commit, commitDate, manifestPath, tests, url => RetryHttpAsync(() => http.GetStreamAsync(url)), Console.Out);
    var path = Path.Combine(wptProjectDirectory, WptBrowsers.FileName);
    await File.WriteAllTextAsync(path, content);
    Console.WriteLine($"Wrote tests/Meziantou.Framework.WebPlatform.Wpt/{WptBrowsers.FileName}");
}

async Task<bool> GenerateWptCoverageAsync(bool check)
{
    var versions = JsonNode.Parse(File.ReadAllText(versionsPath))!.AsObject();
    var entry = versions["wpt"]!.AsObject();
    var commit = (string)entry["commit"]!;
    var manifestUrl = (string?)entry["manifest"] ?? throw new InvalidOperationException("tests/Meziantou.Framework.WebPlatform.SpecData/versions.json has no manifest for wpt. Run 'SpecUpdate update wpt'.");
    var manifestPath = await EnsureManifestAsync(Path.Combine(root, "tests", "Meziantou.Framework.WebPlatform.External", "wpt"), manifestUrl);
    var wptProjectDirectory = Path.Combine(root, "tests", "Meziantou.Framework.WebPlatform.Wpt");
    var result = WptCoverage.Generate(manifestPath, wptProjectDirectory, commit);

    foreach (var pattern in result.UnusedReasons)
    {
        Console.WriteLine($"warning: the reason of '{pattern}' (wpt-reasons.json) matches no test that does not pass");
    }

    // The results of the browsers are only informative: a test that no longer passes has none until they are downloaded again
    if (result.MissingBrowserResults.Count > 0)
    {
        Console.WriteLine($"warning: {result.MissingBrowserResults.Count} tests that do not pass have no result of the browsers in tests/Meziantou.Framework.WebPlatform.Wpt/{WptBrowsers.FileName} ({string.Join(", ", result.MissingBrowserResults.Take(3))}{(result.MissingBrowserResults.Count > 3 ? ", ..." : "")}): run 'dotnet run --project tools/Meziantou.Framework.WebPlatform.SpecUpdate -- wpt-browsers'");
    }

    // The expectations of the tests that are not in the manifest (moved or removed upstream since they were recorded) are
    // deleted by the generation (e.g. after an update of the pinned revision), and are an error for the check
    if (check)
    {
        foreach (var path in result.StaleExpectations)
        {
            Console.Error.WriteLine($"error: the expectations of '{path}' (tests/Meziantou.Framework.WebPlatform.Wpt/expectations) name a file that is not in the WPT manifest of the revision (moved or removed upstream): run 'dotnet run --project tools/Meziantou.Framework.WebPlatform.SpecUpdate -- wpt-coverage' to remove them");
        }
    }
    else
    {
        RemoveStaleExpectations(Path.Combine(wptProjectDirectory, "expectations"), result.StaleExpectations);
    }

    foreach (var path in result.MissingReasons)
    {
        Console.Error.WriteLine($"error: '{path}' does not pass and has no reason in wpt-reasons.json");
    }

    foreach (var error in result.InvalidReasons)
    {
        Console.Error.WriteLine($"error: invalid reason in {error}");
    }

    // The generated files are the only files of the folder, so the pages of the removed sections are deleted
    var docsDirectory = Path.Combine(root, WptCoverage.OutputDirectory);
    var existingPages = Directory.Exists(docsDirectory)
        ? Directory.EnumerateFiles(docsDirectory, "*", SearchOption.AllDirectories).Select(p => Path.GetRelativePath(docsDirectory, p).Replace(Path.DirectorySeparatorChar, '/')).ToList()
        : [];
    if (check)
    {
        var outdated = result.Pages
            .Where(p => { var path = Path.Combine(docsDirectory, p.Key); return !File.Exists(path) || File.ReadAllText(path).ReplaceLineEndings("\n") != p.Value; })
            .Select(p => p.Key)
            .Concat(existingPages.Where(p => !result.Pages.ContainsKey(p)))
            .ToList();
        if (outdated.Count > 0)
        {
            Console.Error.WriteLine($"The WPT coverage pages are out of date ({string.Join(", ", outdated.Take(5))}{(outdated.Count > 5 ? ", ..." : "")}). Run 'dotnet run --project tools/Meziantou.Framework.WebPlatform.SpecUpdate -- wpt-coverage'.");
            return false;
        }

        Console.WriteLine($"{WptCoverage.OutputDirectory} is up to date");
        return result.MissingReasons.Count == 0 && result.InvalidReasons.Count == 0 && result.StaleExpectations.Count == 0;
    }

    foreach (var page in existingPages.Where(p => !result.Pages.ContainsKey(p)))
    {
        File.Delete(Path.Combine(docsDirectory, page));
    }

    foreach (var (page, content) in result.Pages)
    {
        var path = Path.Combine(docsDirectory, page);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, content);
    }

    Console.WriteLine($"Wrote {WptCoverage.OutputDirectory}/{WptCoverage.IndexPath} and {result.Pages.Count(p => p.Key.EndsWith(".md", StringComparison.Ordinal)) - 1} section pages ({result.MissingReasons.Count} tests without reason)");
    return result.InvalidReasons.Count == 0;
}

// Removes the entries of the expectation files (all their variants) of the test files that are not in the manifest, with the
// format of the files written by the WPT runner (WPT_UPDATE_EXPECTATIONS=1). A file without entries is deleted.
static void RemoveStaleExpectations(string expectationsDirectory, IReadOnlyList<string> stalePaths)
{
    if (stalePaths.Count == 0)
        return;

    var stale = stalePaths.ToHashSet(StringComparer.Ordinal);
    var options = new JsonSerializerOptions { WriteIndented = true, Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping, RespectNullableAnnotations = true, RespectRequiredConstructorParameters = true };
    var removed = 0;
    foreach (var file in Directory.EnumerateFiles(expectationsDirectory, "*.json").Order(StringComparer.Ordinal))
    {
        var expectations = JsonNode.Parse(File.ReadAllText(file))!.AsObject();
        var keys = expectations.Select(p => p.Key).Where(key => stale.Contains(key.Split('?', '#')[0])).ToList();
        if (keys.Count == 0)
            continue;

        foreach (var key in keys)
        {
            expectations.Remove(key);
        }

        removed += keys.Count;
        if (expectations.Count == 0)
        {
            File.Delete(file);
        }
        else
        {
            File.WriteAllText(file, expectations.ToJsonString(options) + "\n");
        }
    }

    Console.WriteLine($"Removed the expectations of {stalePaths.Count} test files that are not in the WPT manifest of the revision ({removed} entries)");
}

bool Verify()
{
    var versions = JsonNode.Parse(File.ReadAllText(versionsPath))!.AsObject();
    var success = true;
    foreach (var (name, entryNode) in versions)
    {
        var files = entryNode!["files"]?.AsObject();
        if (files is null)
            continue;

        var actual = ComputeChecksums(Path.Combine(specDataDirectory, name));
        if (!JsonNode.DeepEquals(actual, files))
        {
            Console.Error.WriteLine($"tests/Meziantou.Framework.WebPlatform.SpecData/{name} does not match versions.json. Run 'SpecUpdate update {name}'.");
            success = false;
        }
    }

    return success;
}

JsonObject LoadSources() => JsonNode.Parse(File.ReadAllText(sourcesPath))!.AsObject();

static HttpClient CreateHttpClient()
{
    var http = new HttpClient();
    http.DefaultRequestHeaders.UserAgent.Add(new ProductInfoHeaderValue("Meziantou.Framework.WebPlatform.SpecUpdate", "1.0"));
    return http;
}

static async Task<(string Commit, string Manifest)> ResolveManifestReleaseAsync(HttpClient http, string repo)
{
    var json = JsonNode.Parse(await RetryHttpAsync(() => http.GetStringAsync(new Uri($"https://api.github.com/repos/{repo}/releases/latest"))))!;
    var commit = (string)json["target_commitish"]!;
    var assetName = $"MANIFEST-{commit}.json.gz";
    var asset = json["assets"]!.AsArray().FirstOrDefault(a => (string?)a!["name"] == assetName)
        ?? throw new InvalidOperationException($"The release '{json["tag_name"]}' of {repo} has no asset '{assetName}'");
    return (commit, (string)asset!["browser_download_url"]!);
}

static async Task<string> ResolveCommitAsync(HttpClient http, string repo, string reference)
{
    var json = JsonNode.Parse(await RetryHttpAsync(() => http.GetStringAsync(new Uri($"https://api.github.com/repos/{repo}/commits/{reference}"))))!;
    return (string)json["sha"]!;
}

static void SparseCheckout(string repo, string commit, string[] paths, Action<string> action)
{
    var directory = Path.Combine(Path.GetTempPath(), "specupdate-" + Guid.NewGuid().ToString("N"));
    Directory.CreateDirectory(directory);
    try
    {
        Run("git", $"init -q \"{directory}\"");
        Run("git", $"-C \"{directory}\" remote add origin https://github.com/{repo}.git");
        Run("git", $"-C \"{directory}\" sparse-checkout set --no-cone {string.Join(' ', paths.Select(p => "\"/" + p.TrimStart('/') + "\""))}");
        GitWithRetry(directory, $"fetch -q --depth 1 --filter=blob:none origin {commit}");
        GitWithRetry(directory, "checkout -q FETCH_HEAD");
        action(directory);
    }
    finally
    {
        DeleteDirectory(directory);
    }
}

static void CopyPath(string source, string destination)
{
    if (File.Exists(source))
    {
        Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
        File.Copy(source, destination, overwrite: true);
        return;
    }

    if (Directory.Exists(source))
    {
        foreach (var file in Directory.EnumerateFiles(source, "*", SearchOption.AllDirectories))
        {
            CopyPath(file, Path.Combine(destination, Path.GetRelativePath(source, file)));
        }

        return;
    }

    throw new FileNotFoundException($"'{source}' does not exist in the checkout");
}

// Expands the glob-like patterns of a path (e.g. "ed/idl/*.idl", "css/*/parsing"): '*' matches any part of a single
// segment, as in the sparse checkout patterns. Returns the matching paths, relative to the directory.
static IEnumerable<string> ExpandPattern(string directory, string pattern)
{
    var matches = new List<string> { "" };
    var isPattern = false;
    foreach (var segment in pattern.Trim('/').Split('/'))
    {
        var next = new List<string>();
        foreach (var match in matches)
        {
            var current = Path.Combine(directory, match);
            if (!segment.Contains('*', StringComparison.Ordinal))
            {
                // A literal path must exist, but a pattern only matches the paths that exist
                var path = Path.Combine(match, segment);
                if (!isPattern || Path.Exists(Path.Combine(directory, path)))
                {
                    next.Add(path);
                }
            }
            else if (Directory.Exists(current))
            {
                next.AddRange(Directory.EnumerateFileSystemEntries(current, segment).Order(StringComparer.Ordinal).Select(entry => Path.Combine(match, Path.GetFileName(entry))));
            }
        }

        matches = next;
        isPattern |= segment.Contains('*', StringComparison.Ordinal);
    }

    return matches;
}

static JsonObject ComputeChecksums(string directory)
{
    var result = new JsonObject();
    foreach (var file in Directory.EnumerateFiles(directory, "*", SearchOption.AllDirectories).Order(StringComparer.Ordinal))
    {
        var relativePath = Path.GetRelativePath(directory, file).Replace('\\', '/');
        result[relativePath] = Convert.ToHexStringLower(SHA256.HashData(File.ReadAllBytes(file)));
    }

    return result;
}

static void RecreateDirectory(string path)
{
    DeleteDirectory(path);
    Directory.CreateDirectory(path);
}

static void DeleteDirectory(string path)
{
    if (!Directory.Exists(path))
        return;

    foreach (var file in Directory.EnumerateFiles(path, "*", SearchOption.AllDirectories))
    {
        File.SetAttributes(file, FileAttributes.Normal);
    }

    Directory.Delete(path, recursive: true);
}

static void Run(string fileName, string arguments)
{
    using var process = Process.Start(new ProcessStartInfo(fileName, arguments) { RedirectStandardError = true, UseShellExecute = false })!;
    var error = process.StandardError.ReadToEnd();
    process.WaitForExit();
    if (process.ExitCode != 0)
        throw new InvalidOperationException($"'{fileName} {arguments}' failed with exit code {process.ExitCode}: {error}");
}

static void Git(string directory, string arguments) => Run("git", $"-C \"{directory}\" {arguments}");

// Runs a git command that downloads objects from the remote. The commands are idempotent, so a failed attempt can be run again.
static void GitWithRetry(string directory, string arguments)
{
    for (var attempt = 1; ; attempt++)
    {
        try
        {
            Git(directory, arguments);
            return;
        }
        catch (InvalidOperationException ex) when (attempt < MaxDownloadAttempts)
        {
            Thread.Sleep(ReportRetry(attempt, ex));
        }
    }
}

// Runs an HTTP request, retrying the transient errors: a network error, a timeout, or a 408, 429 or 5xx response
static async Task<T> RetryHttpAsync<T>(Func<Task<T>> request)
{
    for (var attempt = 1; ; attempt++)
    {
        try
        {
            return await request();
        }
        catch (Exception ex) when (attempt < MaxDownloadAttempts && ex is HttpRequestException { StatusCode: null or HttpStatusCode.RequestTimeout or HttpStatusCode.TooManyRequests or >= HttpStatusCode.InternalServerError } or TaskCanceledException)
        {
            await Task.Delay(ReportRetry(attempt, ex));
        }
    }
}

static TimeSpan ReportRetry(int attempt, Exception exception)
{
    var delay = TimeSpan.FromSeconds(1 << attempt);
    Console.WriteLine($"warning: attempt {attempt}/{MaxDownloadAttempts} failed, retrying in {delay.TotalSeconds}s: {exception.Message.TrimEnd()}");
    return delay;
}

static string RunWithOutput(string fileName, string arguments)
{
    using var process = Process.Start(new ProcessStartInfo(fileName, arguments) { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false })!;
    var errorTask = process.StandardError.ReadToEndAsync();
    var output = process.StandardOutput.ReadToEnd();
    process.WaitForExit();
    if (process.ExitCode != 0)
        throw new InvalidOperationException($"'{fileName} {arguments}' failed with exit code {process.ExitCode}: {errorTask.Result}");

    return output;
}

static string? TryRun(string fileName, string arguments)
{
    try
    {
        using var process = Process.Start(new ProcessStartInfo(fileName, arguments) { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false })!;
        var output = process.StandardOutput.ReadToEnd();
        process.WaitForExit();
        return process.ExitCode == 0 ? output : null;
    }
    catch (System.ComponentModel.Win32Exception)
    {
        return null;
    }
}

static string FindRepositoryRoot()
{
    var directory = AppContext.BaseDirectory;
    while (directory is not null && !File.Exists(Path.Combine(directory, "Meziantou.Framework.slnx")))
    {
        directory = Path.GetDirectoryName(directory);
    }

    return directory ?? throw new InvalidOperationException("Cannot find the repository root");
}
