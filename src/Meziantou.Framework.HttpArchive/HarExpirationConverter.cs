using System.Text.Json;
using System.Text.Json.Serialization;

namespace Meziantou.Framework.HttpArchive;

/// <summary>
/// Reads the expirations of the cookies and of the cache entries, the only optional dates of the format. Tools also write
/// HTTP dates, copied from the headers, and values that are not dates, such as an empty string or "Session" for a session
/// cookie: these are read as <see langword="null"/>.
/// </summary>
internal sealed class HarExpirationConverter : JsonConverter<DateTimeOffset?>
{
    // The formats of RFC 9110 and the variants that the cookies use, without the day of the week and the time zone
    private static readonly string[] HttpDateFormats =
    [
        "d MMM yyyy H:m:s",
        "d-MMM-yyyy H:m:s",
        "d-MMM-yy H:m:s",
        "MMM d H:m:s yyyy",
    ];

    private static readonly DateTimeFormatInfo HttpDateFormatInfo = CreateHttpDateFormatInfo();

    public override DateTimeOffset? Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        if (reader.TokenType is JsonTokenType.String)
        {
            if (reader.TryGetDateTimeOffset(out var value))
                return value;

            return TryParseHttpDate(reader.GetString(), out value) ? value : null;
        }

        // The serializer buffers the whole value before it calls a converter, so this never needs more data
        if (!reader.TrySkip())
            throw new JsonException();

        return null;
    }

    public override void Write(Utf8JsonWriter writer, DateTimeOffset? value, JsonSerializerOptions options)
    {
        if (value is { } date)
        {
            writer.WriteStringValue(date);
        }
        else
        {
            writer.WriteNullValue();
        }
    }

    private static bool TryParseHttpDate(ReadOnlySpan<char> text, out DateTimeOffset value)
    {
        // "Wed, 21 Oct 2026 07:28:00 GMT", "Wednesday, 21-Oct-26 07:28:00 GMT", "Wed Oct 21 07:28:00 2026"
        text = text.Trim();
        var index = text.IndexOf(' ');
        if (index > 0 && !char.IsAsciiDigit(text[0]))
        {
            text = text[index..];
        }

        // An HTTP date is always in UTC, and the names are not case-sensitive in a cookie
        if (text.EndsWith(" GMT", StringComparison.OrdinalIgnoreCase) || text.EndsWith(" UTC", StringComparison.OrdinalIgnoreCase))
        {
            text = text[..^4];
        }

        return DateTimeOffset.TryParseExact(text, HttpDateFormats, HttpDateFormatInfo, DateTimeStyles.AllowWhiteSpaces | DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out value);
    }

    private static DateTimeFormatInfo CreateHttpDateFormatInfo()
    {
        // RFC 6265: the years 70 to 99 are in the 20th century, and 00 to 69 in the 21st century. The default depends on
        // the settings of the user on Windows.
        var result = (DateTimeFormatInfo)DateTimeFormatInfo.InvariantInfo.Clone();
        result.Calendar = new GregorianCalendar { TwoDigitYearMax = 2069 };
        return result;
    }
}
