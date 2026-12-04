using Meziantou.Framework.Yaml.Serialization;

namespace Meziantou.Framework.Yaml.Fuzz;

/// <summary>The source-generated metadata of the payload of <see cref="YamlTypedFuzzTarget"/>.</summary>
/// <remarks>
/// The source generator does not read <see cref="YamlPolymorphismOptions.DerivedTypeMappings"/>: the mappings that the
/// options of the target register for the reflection-based serializer are declared again on the context.
/// </remarks>
[YamlSerializable(typeof(YamlTypedFuzzTarget.TypedPayload))]
[YamlDerivedTypeMapping(typeof(YamlTypedFuzzTarget.TypedPlugin), typeof(YamlTypedFuzzTarget.TypedAudioPlugin), "audio", Tag = "!audio")]
[YamlDerivedTypeMapping(typeof(YamlTypedFuzzTarget.TypedPlugin), typeof(YamlTypedFuzzTarget.TypedVideoPlugin), 2)]
internal sealed partial class TypedFuzzContext : YamlSerializerContext
{
    public TypedFuzzContext(YamlSerializerOptions options)
        : base(options)
    {
    }
}
