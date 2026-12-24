using System.Buffers.Text;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Meziantou.Framework.HttpArchive;

/// <summary>
/// Reads the values of the vendor-specific fields. JavaScript writes an unpaired surrogate as an escape sequence, which
/// <see cref="JsonElement"/> accepts, but cannot return or write: the archive could not be written. As in any text that is
/// converted to UTF-8, it is replaced with U+FFFD.
/// </summary>
internal sealed class HarJsonElementConverter : JsonConverter<JsonElement>
{
    public override JsonElement Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        var element = JsonElement.ParseValue(ref reader);
        return ReplaceUnpairedSurrogates(JsonMarshal.GetRawUtf8Value(element)) is { } json ? JsonElement.Parse(json) : element;
    }

    public override void Write(Utf8JsonWriter writer, JsonElement value, JsonSerializerOptions options)
    {
        value.WriteTo(writer);
    }

    /// <summary>Returns the JSON without its unpaired surrogates, or <see langword="null"/> when it has none.</summary>
    private static byte[]? ReplaceUnpairedSurrogates(ReadOnlySpan<byte> json)
    {
        const int EscapeLength = 6; // \uXXXX

        byte[]? result = null;
        var index = 0;
        while (json[index..].IndexOf((byte)'\\') is >= 0 and var offset)
        {
            index += offset;
            if (!TryReadCharacter(json[index..], out var character))
            {
                // Skip the character that follows the backslash, which can be another backslash
                index += 2;
            }
            else if (char.IsHighSurrogate(character) && TryReadCharacter(json[(index + EscapeLength)..], out var nextCharacter) && char.IsLowSurrogate(nextCharacter))
            {
                index += 2 * EscapeLength;
            }
            else
            {
                if (char.IsSurrogate(character))
                {
                    result ??= json.ToArray();
                    @"\uFFFD"u8.CopyTo(result.AsSpan(index));
                }

                index += EscapeLength;
            }
        }

        return result;

        static bool TryReadCharacter(ReadOnlySpan<byte> json, out char value)
        {
            if (json.StartsWith(@"\u"u8) && Utf8Parser.TryParse(json.Slice(2, 4), out ushort codeUnit, out _, 'x'))
            {
                value = (char)codeUnit;
                return true;
            }

            value = default;
            return false;
        }
    }
}
