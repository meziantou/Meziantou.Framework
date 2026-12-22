#nullable disable
using BenchmarkDotNet.Attributes;
using Meziantou.Framework.Globbing;

namespace Meziantou.Framework.Globbing.Benchmarks;

[MemoryDiagnoser]
[MarkdownExporterAttribute.Default]
public class GlobCollectionBenchmark
{
    private static readonly string[] Paths =
    [
        "readme.md",
        "src/App/Program.cs",
        "src/App/Models/Customer.g.cs",
        "src/App/obj/Debug/net11.0/AssemblyInfo.cs",
        "src/node_modules/package/dist/index.js",
        "tests/App.Tests/Data/a/b/c/d/sample.json",
    ];

    private GlobCollection _globs;
    private GlobCollection _gitIgnore;

    [Params(2, 10, 100, 500)]
    public int PatternCount { get; set; }

    [GlobalSetup]
    public void Initialize()
    {
        var excludes = Enumerable.Range(0, PatternCount)
            .Select(i => (i % 4) switch
            {
                0 => $"**/directory{i.ToString(CultureInfo.InvariantCulture)}/**",
                1 => $"**/*.extension{i.ToString(CultureInfo.InvariantCulture)}",
                2 => $"**/file{i.ToString(CultureInfo.InvariantCulture)}.txt",
                _ => $"**/prefix{i.ToString(CultureInfo.InvariantCulture)}*",
            })
            .ToArray();

        _globs = new GlobCollection([Glob.Parse("**/*", GlobDialect.Standard), .. excludes.Select(pattern => Glob.Parse("!" + pattern, GlobDialect.Standard))]);
        _gitIgnore = GlobCollection.ParseGitIgnore(string.Join('\n', excludes));
    }

    [Benchmark]
    public int IsMatch() => CountMatches(_globs);

    [Benchmark]
    public int IsMatch_GitIgnore() => CountMatches(_gitIgnore);

    private static int CountMatches(GlobCollection globs)
    {
        var count = 0;
        foreach (var path in Paths)
        {
            if (globs.IsMatch(path))
            {
                count++;
            }
        }

        return count;
    }
}
