using System.Text.Json.Serialization;

namespace Meziantou.FileReferencer;

[JsonSourceGenerationOptions(RespectNullableAnnotations = true, RespectRequiredConstructorParameters = true)]
[JsonSerializable(typeof(FileReferences))]
internal sealed partial class SourceGenerationContext : JsonSerializerContext
{
}
