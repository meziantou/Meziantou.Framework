using System.Collections.ObjectModel;
using Meziantou.Framework.Yaml.Serialization;

namespace Meziantou.Framework.Yaml.Benchmarks;

/// <summary>The source-generated metadata of the orders of <see cref="DocumentBenchmarks"/> and of the mappings of <see cref="SpecificDocumentBenchmarks"/>.</summary>
[YamlSerializable(typeof(Collection<DocumentBenchmarks.Order>))]
[YamlSerializable(typeof(Dictionary<string, Dictionary<string, string>>))]
[YamlSerializable(typeof(Dictionary<string, SpecificDocumentBenchmarks.MergeEntry>))]
internal sealed partial class BenchmarkYamlContext : YamlSerializerContext
{
    public BenchmarkYamlContext(YamlSerializerOptions options)
        : base(options)
    {
    }
}
