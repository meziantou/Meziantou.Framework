using System.Text.Json.Serialization;

namespace Meziantou.Framework.ChromiumTracing.Fuzz;

[JsonSerializable(typeof(FuzzPayload))]
[JsonSourceGenerationOptions(RespectNullableAnnotations = true, RespectRequiredConstructorParameters = true)]
internal sealed partial class FuzzJsonContext : JsonSerializerContext;
