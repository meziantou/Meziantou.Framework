using Meziantou.Framework.Yaml.Serialization;

namespace Meziantou.Framework.Yaml.Fuzz;

/// <summary>The source-generated metadata of the payload of <see cref="YamlGeneratedMembersFuzzTarget"/>.</summary>
[YamlSourceGenerationOptions(Converters = [typeof(YamlGeneratedMembersFuzzTarget.NegateFactory)])]
[YamlSerializable(typeof(YamlGeneratedMembersFuzzTarget.MembersPayload))]
internal sealed partial class GeneratedMembersFuzzContext : YamlSerializerContext;
