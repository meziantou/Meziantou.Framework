using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using BenchmarkDotNet.Attributes;

namespace Meziantou.Framework.JsonPath.Benchmarks;

/// <summary>
/// Queries that select a member of each of 1,000 small books, and read the values but not the paths. Evaluating a parsed query
/// and parsing it are also measured apart, as parsing takes a large part of the time of a query that selects few nodes.
/// </summary>
[MemoryDiagnoser]
public class BookQueryBenchmark
{
    private JsonDocument _jsonDocument = null!;
    private JsonNode _jsonNode = null!;
    private global::Meziantou.Framework.Json.JsonPath _path = null!;

    [Params(
        "$.store.books[*].id",
        "$.store.books[::-1].id",
        "$.store.books[*]['clé é']",
        "$.store.books[10:100:7].id",
        "$..price",
        "$.store.books[?(@.price < 10)].id",
        "$.store.books[*]['id','title']",
        "$..books[?@..price].id",
        "$..*")]
    public string Query { get; set; } = null!;

    [GlobalSetup]
    public void Setup()
    {
        var json = new StringBuilder("""{"store":{"books":[""");
        for (var i = 0; i < 1000; i++)
        {
            if (i > 0)
            {
                json.Append(',');
            }

            var isbn = i % 3 is 0 ? ""","isbn":"x" """ : "";
            json.Append(CultureInfo.InvariantCulture, $$"""{"id":{{i}},"title":"Book {{i}}","price":{{i % 20}},"clé é":{{i % 7}}{{isbn}}}""");
        }

        json.Append("]}}");
        _jsonDocument = JsonDocument.Parse(json.ToString());
        _jsonNode = JsonNode.Parse(json.ToString())!;
        _path = global::Meziantou.Framework.Json.JsonPath.Parse(Query);
    }

    [GlobalCleanup]
    public void Cleanup()
    {
        _jsonDocument.Dispose();
    }

    [Benchmark]
    public global::Meziantou.Framework.Json.JsonPath Parse() => global::Meziantou.Framework.Json.JsonPath.Parse(Query);

    [Benchmark]
    public int JsonNode_ParseAndEvaluate() => ReadValues(global::Meziantou.Framework.Json.JsonPath.Parse(Query));

    [Benchmark]
    public int JsonNode_Evaluate() => ReadValues(_path);

    [Benchmark]
    public int JsonElement_Evaluate()
    {
        var count = 0;
        foreach (var match in _path.Evaluate(_jsonDocument))
        {
            if (match.Value.ValueKind is not JsonValueKind.Null)
            {
                count++;
            }
        }

        return count;
    }

    private int ReadValues(global::Meziantou.Framework.Json.JsonPath path)
    {
        var count = 0;
        foreach (var match in path.Evaluate(_jsonNode))
        {
            if (match.Value is not null)
            {
                count++;
            }
        }

        return count;
    }
}
