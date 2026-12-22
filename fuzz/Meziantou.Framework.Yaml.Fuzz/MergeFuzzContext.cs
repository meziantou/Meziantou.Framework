using Meziantou.Framework.Yaml.Serialization;

namespace Meziantou.Framework.Yaml.Fuzz;

/// <summary>The source-generated metadata of the types of <see cref="YamlMergeFuzzTarget"/>.</summary>
[YamlSerializable(typeof(Dictionary<string, Dictionary<string, int>?>))]
[YamlSerializable(typeof(Dictionary<string, YamlMergeFuzzTarget.MergeTarget?>))]
[YamlSerializable(typeof(Dictionary<string, YamlMergeFuzzTarget.MergeRecord?>))]
[YamlSerializable(typeof(Dictionary<string, YamlMergeFuzzTarget.MergeExtensible?>))]
[YamlSerializable(typeof(Dictionary<string, YamlMergeFuzzTarget.MergePopulated?>))]
[YamlSerializable(typeof(Dictionary<string, YamlMergeFuzzTarget.MergePopulatedRecord?>))]
internal sealed partial class MergeFuzzContext : YamlSerializerContext
{
    public MergeFuzzContext(YamlSerializerOptions options)
        : base(options)
    {
    }
}
