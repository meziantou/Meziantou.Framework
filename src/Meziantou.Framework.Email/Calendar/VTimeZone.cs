using System.Globalization;
using Meziantou.Framework.Email.Internals;

namespace Meziantou.Framework.Email.Calendar;

/// <summary>The definition of a time zone of an iCalendar object (<c>VTIMEZONE</c>): its observances (<c>STANDARD</c> and <c>DAYLIGHT</c>), with their offsets and the rules of their onsets.</summary>
public sealed class VTimeZone : CalendarComponent
{
    private readonly ChangeTracker _tracker = new();
    private TimeZoneOnsets? _onsets;

    /// <summary>Creates a time zone.</summary>
    public VTimeZone()
        : base("VTIMEZONE")
    {
    }

    /// <summary>Gets or sets the identifier of the time zone (<c>TZID</c>), which the local times refer to.</summary>
    public string? Id
    {
        get => GetProperty("TZID")?.Value;
        set => SetValue("TZID", value);
    }

    /// <summary>Returns the offset from UTC of a local time: the offset of the observance whose last onset is before the time. A local time that an onset skips (a forward transition) has the offset before the onset, and a local time that an onset repeats is the first one, also with the offset before the onset ([RFC 5545] 3.3.5).</summary>
    /// <param name="localTime">The local time.</param>
    /// <returns>The offset, or <see langword="null"/> when the time zone has no observance with an offset.</returns>
    /// <exception cref="NotSupportedException">The recurrence rule of an observance has parts <see cref="RecurrenceRule.GetOccurrences(DateTime)"/> does not support. <c>BYHOUR</c>, <c>BYMINUTE</c> and <c>BYSECOND</c> are supported when their value is the one of the <c>DTSTART</c> of the observance. Or the observances have more than 10,000 onsets in total before the time.</exception>
    public TimeSpan? GetUtcOffset(DateTime localTime) => GetOnsets().GetOffsets(localTime.Ticks, isUtc: false)?.Offset;

    /// <summary>Returns the offset from UTC at a time in UTC, and the offset before the last transition.</summary>
    internal (TimeSpan Offset, TimeSpan PreviousOffset)? GetOffsetsAtUtc(DateTime utcTime) => GetOnsets().GetOffsets(utcTime.Ticks, isUtc: true);

    /// <summary>Returns the onsets of the observances, which are computed again only when the observances have changed.</summary>
    internal TimeZoneOnsets GetOnsets()
    {
        if (_onsets is { } onsets && onsets.Version == _tracker.Version)
        {
            return onsets;
        }

        onsets = TimeZoneOnsets.Create(this, _tracker);
        _onsets = onsets.IsTracked ? onsets : null;
        return onsets;
    }

    /// <summary>Reads an offset such as <c>+0100</c>, <c>-0500</c> or <c>+053000</c>.</summary>
    internal static TimeSpan? ParseOffset(string? value)
    {
        value = value?.Trim();
        if (value is null || value.Length is not (5 or 7) || value[0] is not ('+' or '-'))
        {
            return null;
        }

        if (!int.TryParse(value.AsSpan(1, 2), NumberStyles.None, CultureInfo.InvariantCulture, out var hours) || !int.TryParse(value.AsSpan(3, 2), NumberStyles.None, CultureInfo.InvariantCulture, out var minutes))
        {
            return null;
        }

        var seconds = 0;
        if (value.Length == 7 && !int.TryParse(value.AsSpan(5, 2), NumberStyles.None, CultureInfo.InvariantCulture, out seconds))
        {
            return null;
        }

        if (hours > 23 || minutes > 59 || seconds > 59)
        {
            return null;
        }

        var offset = new TimeSpan(hours, minutes, seconds);
        return value[0] == '-' ? -offset : offset;
    }
}
