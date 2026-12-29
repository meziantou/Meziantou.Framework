using System.Collections.ObjectModel;
using System.Globalization;
using BenchmarkDotNet.Attributes;
using Meziantou.Framework.Yaml.Nodes;

namespace Meziantou.Framework.Yaml.Benchmarks;

/// <summary>Measures documents that depend on one feature: the prefixes of the tags, the merge keys and the characters that are not ASCII.</summary>
[MemoryDiagnoser]
public class SpecificDocumentBenchmarks
{
    private static readonly YamlSerializerOptions MergeOptions = new() { ReferenceHandling = YamlReferenceHandling.Preserve };
    private static readonly YamlSerializerOptions SerializationOptions = new() { PropertyNamingPolicy = YamlNamingPolicy.CamelCase };

    private readonly string _longTagPrefix = "%TAG !e! tag:example.com,2000:" + new string('x', 500) + "\n---\n" + string.Concat(Enumerable.Repeat("- !e!a b\n", 1000));
    private readonly string _mergeChain = "m0: &m0 {k: v}\n" + string.Concat(Enumerable.Range(1, 20).Select(i => string.Create(CultureInfo.InvariantCulture, $"m{i}: &m{i} {{<<: *m{i - 1}, k{i}: v}}\n")));
    private readonly string _nestedMerges = "a: &a {x: 1, y: 2}\nb: &b {<<: *a, y: 3}\n" + string.Concat(Enumerable.Range(0, 100).Select(i => string.Create(CultureInfo.InvariantCulture, $"m{i}: {{<<: *b, z: 4}}\n")));
    private readonly string _mappingsWithoutMerge = string.Concat(Enumerable.Range(0, 100).Select(i => string.Create(CultureInfo.InvariantCulture, $"m{i}: {{x: 1, y: 3, z: 4}}\n")));
    private readonly Configuration _ascii = CreateConfiguration("server at the summer place, hello world");
    private readonly Configuration _nonAscii = CreateConfiguration("serveur à été 日本語 👨\u200D👩\u200D👧 مرحبا");

    [Benchmark]
    public YamlStream LoadModel_LongTagPrefix() => YamlStream.Load(new StringReader(_longTagPrefix));

    [Benchmark]
    public int Deserialize_MergeChain() => Deserialize(_mergeChain);

    [Benchmark]
    public int Deserialize_NestedMerges() => Deserialize(_nestedMerges);

    [Benchmark]
    public int Deserialize_MappingsWithoutMerge() => Deserialize(_mappingsWithoutMerge);

    [Benchmark]
    public string Serialize_Ascii() => YamlSerializer.Serialize(_ascii, SerializationOptions);

    [Benchmark]
    public string Serialize_NonAscii() => YamlSerializer.Serialize(_nonAscii, SerializationOptions);

    private static int Deserialize(string yaml) => YamlSerializer.Deserialize<Dictionary<string, Dictionary<string, string>>>(yaml, MergeOptions)!.Count;

    private static Configuration CreateConfiguration(string text) => new()
    {
        Name = text,
        Enabled = true,
        Ratio = 1.5,
        Tags = [text, "b", "true", "12"],
        Servers = new Collection<Server>([.. Enumerable.Range(0, 200).Select(i => new Server { Host = "host" + i.ToString(CultureInfo.InvariantCulture), Port = 1000 + i, Description = text })]),
    };

    public sealed class Configuration
    {
        public string? Name { get; set; }

        public bool Enabled { get; set; }

        public double Ratio { get; set; }

        public Collection<string>? Tags { get; set; }

        public Collection<Server>? Servers { get; set; }
    }

    public sealed class Server
    {
        public string? Host { get; set; }

        public int Port { get; set; }

        public string? Description { get; set; }
    }
}
