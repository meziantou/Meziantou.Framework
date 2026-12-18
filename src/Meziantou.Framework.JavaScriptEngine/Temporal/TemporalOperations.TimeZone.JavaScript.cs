namespace Meziantou.Framework.Temporal.Core;

internal static partial class TemporalOperations
{
    /// <summary>SystemTimeZoneIdentifier(): the primary identifier of the time zone of the engine.</summary>
    public static TemporalTimeZone SystemTimeZoneIdentifier(JsEngine engine)
    {
        var record = engine.SystemTimeZone;
        if (TimeZoneInfoConverter.IsOffsetIdentifier(record.Identifier))
            return TemporalTimeZone.FromOffset(record.Zone.GetOffsetSeconds(0) / 60);

        if (record.Identifier != record.PrimaryIdentifier && TimeZoneDatabase.Default.TryGetTimeZone(record.PrimaryIdentifier, out var primary))
        {
            record = primary;
        }

        return TemporalTimeZone.FromNamed(record);
    }

    /// <summary>ToTemporalTimeZoneIdentifier(temporalTimeZoneLike)</summary>
    public static TemporalTimeZone ToTemporalTimeZoneIdentifier(JsValue temporalTimeZoneLike)
    {
        if (temporalTimeZoneLike.Cell is JsZonedDateTime zonedDateTime)
            return zonedDateTime.TimeZone;

        if (temporalTimeZoneLike.Cell is not JsString str)
            return ThrowHelper.ThrowTypeError<TemporalTimeZone>("The time zone must be a string or a Temporal.ZonedDateTime");

        var parseResult = ParseTemporalTimeZoneString(str.ToString());
        if (parseResult.IsOffset)
            return TemporalTimeZone.FromOffset(parseResult.OffsetMinutes);

        return GetAvailableNamedTimeZone(parseResult.Name!);
    }

    /// <summary>ToOffsetString(argument)</summary>
    public static string ToOffsetString(JsValue argument)
    {
        var offset = JsOperations.ToPrimitive(argument, JsOperations.PreferredType.String);
        if (offset.Cell is not JsString str)
            return ThrowHelper.ThrowTypeError<string>("The offset must be a string");

        var text = str.ToString();
        ParseDateTimeUtcOffset(text);
        return text;
    }
}
