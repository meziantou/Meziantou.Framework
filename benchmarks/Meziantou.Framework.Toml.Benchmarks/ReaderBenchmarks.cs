using BenchmarkDotNet.Attributes;
using Meziantou.Framework.Toml.Nodes;

namespace Meziantou.Framework.Toml.Benchmarks;

/// <summary>
/// Reads the documents of the benchmark corpus with <see cref="Utf8TomlReader"/>, <see cref="TomlDocument"/> and the mutable model.
/// </summary>
[MemoryDiagnoser]
public class ReaderBenchmarks
{
    private byte[] _utf8 = null!;

    [Params("config", "twitter", "basic-values", "large-tables", "nested-arrays", "tables-of-nested-arrays", "short-arrays", "dotted-keys", "dates", "arrays-of-tables", "numbers", "strings", "non-ascii", "inline-tables")]
    public string Document { get; set; } = null!;

    [GlobalSetup]
    public void Setup()
    {
        _utf8 = BenchmarkCorpus.GetUtf8(Document);
    }

    [Benchmark(Baseline = true)]
    public int Utf8TomlReader_Tokens()
    {
        var reader = new Utf8TomlReader(_utf8);
        var count = 0;
        while (reader.Read())
        {
            count++;
        }

        return count;
    }

    [Benchmark]
    public int TomlDocument_Parse()
    {
        using var document = TomlDocument.Parse(_utf8);
        return document.RootElement.GetPropertyCount();
    }

    [Benchmark]
    public int TomlDocument_ParseAndReadAllValues()
    {
        using var document = TomlDocument.Parse(_utf8);
        return Visit(document.RootElement);

        static int Visit(TomlElement element)
        {
            switch (element.ValueKind)
            {
                case TomlValueKind.Table:
                {
                    var count = 0;
                    foreach (var property in element.EnumerateTable())
                    {
                        count += Visit(property.Value);
                    }

                    return count;
                }

                case TomlValueKind.Array:
                {
                    var count = 0;
                    foreach (var item in element.EnumerateArray())
                    {
                        count += Visit(item);
                    }

                    return count;
                }

                case TomlValueKind.String:
                    return element.GetString().Length;
                case TomlValueKind.Integer:
                    return (int)element.GetInt64();
                default:
                    return 1;
            }
        }
    }

    [Benchmark]
    public int TomlTable_Parse()
    {
        return TomlTable.Parse(_utf8).Count;
    }

    [Benchmark]
    public int TomlSerializer_DeserializeTomlTable()
    {
        return TomlSerializer.Deserialize<TomlTable>(_utf8)!.Count;
    }
}
