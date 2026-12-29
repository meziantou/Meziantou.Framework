using Meziantou.Framework.Toml.Serialization;
using static Meziantou.Framework.Toml.Benchmarks.BenchmarkModels;

namespace Meziantou.Framework.Toml.Benchmarks;

// The keys of the corpus are camelCase (single lowercase words)
[TomlSourceGenerationOptions(PropertyNamingPolicy = TomlKnownNamingPolicy.CamelCase)]
[TomlSerializable(typeof(BenchmarkConfig))]
[TomlSerializable(typeof(BenchmarkRecordConfig))]
[TomlSerializable(typeof(BenchmarkServerList))]
internal sealed partial class BenchmarkTomlContext : TomlSerializerContext;
