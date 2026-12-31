using System.Globalization;
using System.Text;

namespace Meziantou.Framework.Toml.Benchmarks;

internal static class BenchmarkCorpus
{
    // "twitter": the statuses of the twitter.json benchmark, with long strings and nested tables.
    // "config": a configuration file with tables, arrays of tables, dotted keys, inline tables and dates.
    // The other documents have one kind of content.
    public static byte[] GetUtf8(string name)
    {
        var toml = name switch
        {
            "config" => CreateConfig(packageCount: 500),
            "basic-values" => CreateTables("name = \"value\"\ncount = 42\nratio = 0.5\nenabled = true\ntags = [\"a\", \"b\", \"c\"]\ndescription = \"A short description\"\n"),
            "large-tables" => CreateTables(Repeat(20, i => $"option-{i} = {i}\n")),
            "tables-of-nested-arrays" => Repeat(50, i => $"[t{i}]\na = " + new string('[', 50) + "1" + new string(']', 50) + "\n"),
            "nested-arrays" => "a = [\n" + Repeat(50, _ => new string('[', 50) + "1" + new string(']', 50) + ",\n") + "]\n",
            "short-arrays" => CreateTables("ports = [8000, 8001, 8002]\nnames = [\"alpha\", \"beta\"]\nmatrix = [[1, 0, 0], [0, 1, 0], [0, 0, 1]]\nlines = [\n  \"first\", # comment\n  \"second\",\n]\npoints = [{ x = 1, y = 2 }, { x = 3, y = 4 }]\n"),
            "dotted-keys" => CreateTables("a.b.c = 1\na.b.d = \"x\"\n\"q r\".s = true\nf = { g = 1, h.i = 2, j = {} }\n"),
            "dates" => CreateTables("odt1 = 1979-05-27T07:32:00Z\nodt2 = 1979-05-27T00:32:00.999999-07:00\nldt = 1979-05-27T07:32:00\nld = 1979-05-27\nlt = 07:32:00.5\n"),
            "arrays-of-tables" => Repeat(200, _ => "[[products]]\nname = \"Hammer\"\nsku = 738594937\n[[products.variants]]\ncolor = \"red\"\nsize = 1\n[[products.variants]]\ncolor = \"blue\"\nsize = 2\n\n"),
            "numbers" => CreateTables("i1 = 42\ni2 = -17\ni3 = 1_000\nhex = 0xDEAD_beef\noct = 0o755\nbin = 0b1101\nf1 = 3.1415\nf2 = 6.626e-34\nf3 = -inf\nf4 = nan\nf5 = 5e+22\n"),
            "strings" => CreateTables("basic = \"I'm a string. \\\"quoted\\\" \\u00E9\\n\"\nliteral = 'C:\\Users\\nodejs'\nmbasic = \"\"\"\nThe quick \\\n   brown fox\"\"\"\nmliteral = '''\nraw 'text'\nhere'''\n"),
            "non-ascii" => CreateTables("\"clé\" = \"déjà vu à Montréal\"\n\"ключ\" = \"значение ключа\"\n\"鍵\" = \"日本語のテキスト\"\n"),
            "inline-tables" => Repeat(2, table => $$"""t{{table}} = { {{string.Join(", ", Enumerable.Range(0, 5000).Select(i => $"key{i} = {i}"))}} }""" + "\n"),
            _ => null,
        };
        if (toml is not null)
        {
            return Encoding.UTF8.GetBytes(toml);
        }

        using var stream = typeof(BenchmarkCorpus).Assembly.GetManifestResourceStream("corpus." + name + ".toml")!;
        using var memoryStream = new MemoryStream();
        stream.CopyTo(memoryStream);
        return memoryStream.ToArray();
    }

    // A document with one list of tables, read into BenchmarkServers
    public static string CreateServers(int serverCount, string description)
    {
        return "title = \"My app\"\nenabled = true\nratio = 0.75\ntags = [\"one\", \"two\", \"three\"]\n\n" +
            Repeat(serverCount, i => $"[[servers]]\nhost = \"server{i}.example.com\"\nport = {8000 + i}\ndescription = \"{description}\"\n\n");
    }

    private static string CreateTables(string content) => Repeat(200, i => $"[item{i}]\n{content}\n");

    private static string Repeat(int count, Func<int, string> createText) => string.Concat(Enumerable.Range(0, count).Select(createText));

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
