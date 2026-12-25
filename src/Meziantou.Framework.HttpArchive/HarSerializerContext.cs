using System.Text.Json.Serialization;

namespace Meziantou.Framework.HttpArchive;

[JsonSerializable(typeof(HarDocument))]
[JsonSourceGenerationOptions(
    WriteIndented = false,
    DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    PropertyNameCaseInsensitive = true,
    RespectNullableAnnotations = true,
    RespectRequiredConstructorParameters = true,
    Converters = [typeof(HarInt32Converter), typeof(HarInt64Converter), typeof(HarDoubleConverter), typeof(HarDateTimeOffsetConverter), typeof(HarExpirationConverter), typeof(HarJsonElementConverter)])]
internal sealed partial class HarSerializerContext : JsonSerializerContext;
