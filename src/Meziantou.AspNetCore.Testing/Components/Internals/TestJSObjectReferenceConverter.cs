using System.Text.Json;
using System.Text.Json.Serialization;
using Meziantou.AspNetCore.Testing.Components.JSInterop;
using Microsoft.JSInterop;

namespace Meziantou.AspNetCore.Testing.Components.Internals;

/// <summary>Reads and writes the references to the objects of the page (<c>{ "__jsObjectId": 1 }</c>). The id -1 is <c>null</c>.</summary>
internal sealed class TestJSObjectReferenceConverter(JSRuntime runtime, ComponentJSInterop interop) : JsonConverter<IJSObjectReference>
{
    public override bool CanConvert(Type typeToConvert) => typeToConvert == typeof(IJSObjectReference) || typeToConvert == typeof(TestJSObjectReference);

    public override IJSObjectReference? Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        long? id = null;
        while (reader.Read() && reader.TokenType is not JsonTokenType.EndObject)
        {
            if (reader.TokenType is not JsonTokenType.PropertyName || !reader.ValueTextEquals("__jsObjectId"u8))
                throw new JsonException("The value is not a reference to a JavaScript object");

            reader.Read();
            id = reader.GetInt64();
        }

        return id switch
        {
            null => throw new JsonException("The reference to the JavaScript object has no __jsObjectId"),
            -1 => null,
            _ => new TestJSObjectReference(runtime, id.Value, interop),
        };
    }

    public override void Write(Utf8JsonWriter writer, IJSObjectReference value, JsonSerializerOptions options)
    {
        if (value is not TestJSObjectReference reference)
            throw new JsonException($"The {nameof(IJSObjectReference)} '{value.GetType()}' is not an object of the page");

        writer.WriteStartObject();
        writer.WriteNumber("__jsObjectId", reference.ObjectId);
        writer.WriteEndObject();
    }
}
