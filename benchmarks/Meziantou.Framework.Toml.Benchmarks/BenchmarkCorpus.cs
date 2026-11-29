using System.Globalization;
using System.Text;

namespace Meziantou.Framework.Toml.Benchmarks;

internal static class BenchmarkCorpus
{
    // "twitter": the statuses of the twitter.json benchmark, with long strings and nested tables.
    // "config": a configuration file with tables, arrays of tables, dotted keys, inline tables and dates.
    public static byte[] GetUtf8(string name)
    {
        if (name == "config")
        {
            return Encoding.UTF8.GetBytes(CreateConfig(packageCount: 500));
        }

        using var stream = typeof(BenchmarkCorpus).Assembly.GetManifestResourceStream("corpus." + name + ".toml")!;
        using var memoryStream = new MemoryStream();
        stream.CopyTo(memoryStream);
        return memoryStream.ToArray();
    }

    public static string CreateConfig(int packageCount)
    {
        var builder = new StringBuilder();
        builder.Append("""
            title = "Benchmark configuration"
            version = 3
            enabled = true
            created = 2024-01-02T03:04:05Z

            [server]
            host = "localhost"
            port = 8080
            timeout = 30.5
            tags = ["web", "api", "internal"]
            limits = { cpu = 2, memory = "4GiB" }

            """);
        for (var i = 0; i < packageCount; i++)
        {
            builder.Append(CultureInfo.InvariantCulture, $$"""
                [[packages]]
                name = "package-{{i}}"
                version = "1.{{i % 10}}.{{i % 7}}"
                downloads = {{i * 1_000}}
                rating = {{i % 5}}.5
                stable = {{(i % 2 == 0 ? "true" : "false")}}
                released = 2023-{{(i % 12) + 1:D2}}-{{(i % 28) + 1:D2}}
                authors = ["Author {{i}}", 'Second author']
                description = "A package that does \"things\" number {{i}}"
                dependencies = { core = "1.0", util = "2.{{i % 3}}" }
                metadata.category = "tools"
                metadata.score = {{i % 100}}

                """);
        }

        return builder.ToString();
    }
}
