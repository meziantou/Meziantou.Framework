using System.Diagnostics;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Forms;

namespace Meziantou.AspNetCore.Components;

/// <summary>An input component for editing date and time values using the HTML datetime-local input type.</summary>
/// <typeparam name="TValue">The type of the value. Supported types are <see cref="DateTime"/>, <see cref="DateTimeOffset"/>, and their nullable variants.</typeparam>
/// <remarks>
/// The browser edits the minutes by default, so the values are truncated to the minute. Set the <c>step</c> attribute to
/// a number of seconds, such as <c>step="1"</c>, to edit the seconds too.
/// </remarks>
public class InputDateTime<TValue> : InputDate<TValue>
{
    private const string DefaultParsingErrorMessage = "The {0} field must be a date and time.";

    private const string MinutesFormat = "yyyy-MM-ddTHH:mm";
    private const string SecondsFormat = "yyyy-MM-ddTHH:mm:ss";
    private const string FractionalSecondsFormat = "yyyy-MM-ddTHH:mm:ss.FFFFFFF";

    private static readonly TimeSpan MaxOffset = TimeSpan.FromHours(14);

    // Blazor adds the seconds to the value of the input before it raises the event, whether the input shows them or not.
    // The browsers send a fraction with a step lower than a second: the last format also matches a value without a fraction.
    private static readonly string[] ParsingFormats = [MinutesFormat, FractionalSecondsFormat];

    /// <summary>
    /// Gets or sets the UTC offset to apply when the bound value is a <see cref="DateTimeOffset"/>.
    /// The value is displayed in this offset, and the date and time the user types are read in it.
    /// An HTML <c>datetime-local</c> input carries no timezone, so without this the offset of the machine running the
    /// component is used, which is the server's offset under Blazor Server rather than the user's.
    /// Use <see cref="TimeZoneService"/> to obtain the user's offset.
    /// </summary>
    /// <remarks>
    /// The offset must be a whole number of minutes, from -14 to +14 hours, as the one of a <see cref="DateTimeOffset"/>.
    /// Another value throws an <see cref="ArgumentOutOfRangeException"/> when the component renders. The offset has no
    /// effect, and is not checked, when the bound value is a <see cref="DateTime"/>.
    /// Without an offset, the dates and times that the clock skips at the start of the daylight saving time are not valid.
    /// </remarks>
    [Parameter]
    public TimeSpan? Offset { get; set; }

    // The time zone used when Offset is not set. The tests replace it, as the one of the machine may have no daylight saving time.
    internal TimeZoneInfo LocalTimeZone { get; init; } = TimeZoneInfo.Local;

    /// <inheritdoc />
    [SuppressMessage("Usage", "MA0015:Specify the parameter name in ArgumentException", Justification = "Offset is a parameter of the component")]
    protected override void OnParametersSet()
    {
        if (Offset is { } offset && (Nullable.GetUnderlyingType(typeof(TValue)) ?? typeof(TValue)) == typeof(DateTimeOffset))
        {
            // The constructor of DateTimeOffset throws for these offsets, which would only happen when the user edits the value
            if (offset.Ticks % TimeSpan.TicksPerMinute != 0 || offset < -MaxOffset || offset > MaxOffset)
                throw new ArgumentOutOfRangeException(nameof(Offset), offset, "The offset must be a whole number of minutes, from -14 to +14 hours.");
        }

        Type = InputDateType.DateTimeLocal;
        base.OnParametersSet();
    }

    /// <inheritdoc />
    protected override string FormatValueAsString(TValue? value)
    {
        return value switch
        {
            DateTime dateTimeValue => BindConverter.FormatValue(dateTimeValue, GetDisplayFormat(), CultureInfo.InvariantCulture),
            DateTimeOffset dateTimeOffsetValue => BindConverter.FormatValue(GetDisplayedDateTime(dateTimeOffsetValue), GetDisplayFormat(), CultureInfo.InvariantCulture),
            _ => "",// Handles null for Nullable<DateTime>, etc.
        };
    }

    /// <inheritdoc />
    protected override bool TryParseValueFromString(string? value, [MaybeNullWhen(false)] out TValue result, [NotNullWhen(false)] out string? validationErrorMessage)
    {
        // Unwrap nullable types. We don't have to deal with receiving empty values for nullable
        // types here, because the underlying InputBase already covers that.
        var targetType = Nullable.GetUnderlyingType(typeof(TValue)) ?? typeof(TValue);
        if (targetType != typeof(DateTime) && targetType != typeof(DateTimeOffset))
            throw new InvalidOperationException($"The type '{targetType}' is not a supported date type.");

        if (DateTime.TryParseExact(value, ParsingFormats, CultureInfo.InvariantCulture, DateTimeStyles.None, out var dateTime))
        {
            if (targetType == typeof(DateTime))
            {
                result = (TValue)(object)dateTime;
                validationErrorMessage = null;
                return true;
            }

            if (TryCreateDateTimeOffset(dateTime, out var dateTimeOffset))
            {
                result = (TValue)(object)dateTimeOffset;
                validationErrorMessage = null;
                return true;
            }
        }

        result = default;
        var errorMessage = string.IsNullOrEmpty(ParsingErrorMessage) ? DefaultParsingErrorMessage : ParsingErrorMessage;
        validationErrorMessage = string.Format(CultureInfo.CurrentCulture, errorMessage, DisplayName ?? FieldIdentifier.FieldName);
        return false;
    }

    // The browser shows the seconds only when the step attribute allows a value that is not a whole number of minutes
    private string GetDisplayFormat()
    {
        if (AdditionalAttributes is null || !AdditionalAttributes.TryGetValue("step", out var stepAttribute))
            return MinutesFormat;

        var step = Convert.ToString(stepAttribute, CultureInfo.InvariantCulture);
        if (string.Equals(step, "any", StringComparison.OrdinalIgnoreCase))
            return FractionalSecondsFormat;

        if (!decimal.TryParse(step, NumberStyles.Float, CultureInfo.InvariantCulture, out var seconds) || seconds <= 0 || seconds % 60 == 0)
            return MinutesFormat;

        return seconds % 1 == 0 ? SecondsFormat : FractionalSecondsFormat;
    }

    // The text must be read back as the same instant, so the value is displayed in the offset the text is read in
    private DateTime GetDisplayedDateTime(DateTimeOffset value)
    {
        var offset = Offset ?? LocalTimeZone.GetUtcOffset(value);

        // DateTimeOffset.ToOffset throws when the date and time in the offset are out of range, such as for the default value
        var ticks = Math.Clamp(value.UtcTicks + offset.Ticks, DateTime.MinValue.Ticks, DateTime.MaxValue.Ticks);
        return new DateTime(ticks, DateTimeKind.Unspecified);
    }

    private bool TryCreateDateTimeOffset(DateTime dateTime, out DateTimeOffset result)
    {
        Debug.Assert(dateTime.Kind is DateTimeKind.Unspecified);

        // The clock skips these times at the start of the daylight saving time. Any offset would give an instant that is displayed
        // as another time.
        if (Offset is null && LocalTimeZone.IsInvalidTime(dateTime))
        {
            result = default;
            return false;
        }

        var offset = Offset ?? GetLocalOffset(dateTime);

        // The constructor of DateTimeOffset throws when the UTC date and time are out of range
        var utcTicks = dateTime.Ticks - offset.Ticks;
        if (utcTicks < DateTime.MinValue.Ticks || utcTicks > DateTime.MaxValue.Ticks)
        {
            result = default;
            return false;
        }

        result = new DateTimeOffset(dateTime, offset);
        return true;
    }

    private TimeSpan GetLocalOffset(DateTime dateTime)
    {
        // The times of the hour that is repeated at the end of the daylight saving time have two offsets. Keep the one of the
        // current value, so that changing the minutes does not also move the value by an hour.
        if (CurrentValue is DateTimeOffset currentValue && LocalTimeZone.IsAmbiguousTime(dateTime))
        {
            var currentOffset = LocalTimeZone.GetUtcOffset(currentValue);
            if (LocalTimeZone.GetAmbiguousTimeOffsets(dateTime).Contains(currentOffset))
                return currentOffset;
        }

        return LocalTimeZone.GetUtcOffset(dateTime);
    }
}
