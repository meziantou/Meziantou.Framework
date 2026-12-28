using Meziantou.Framework.Yaml.Serialization;

namespace Meziantou.Framework.Yaml.Fuzz;

/// <summary>The source-generated metadata of the payload of <see cref="YamlCustomCollectionFuzzTarget"/>.</summary>
[YamlSerializable(typeof(YamlCustomCollectionFuzzTarget.CustomCollectionPayload))]
internal sealed partial class CustomCollectionFuzzContext : YamlSerializerContext
{
    public CustomCollectionFuzzContext(YamlSerializerOptions options)
        : base(options)
    {
    }
}
