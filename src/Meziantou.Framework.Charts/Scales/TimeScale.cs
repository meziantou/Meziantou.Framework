namespace Meziantou.Framework.Charts;

/// <summary>
/// A scale of times, in UTC unless <see cref="TimeZone"/> is set. Its ticks fall on calendar boundaries (seconds, minutes,
/// hours, days, weeks, months, years), and each label shows the largest unit the tick does not fall on: <c>2024</c>,
/// <c>Mar</c>, <c>Mar 15</c>, <c>06:00</c>.
/// </summary>
/// <remarks>
/// A <see cref="DateTime"/> is used as it is, as a UTC time, whatever its <see cref="DateTime.Kind"/>: a local time is not
/// converted, so the chart is the same on every machine. A <see cref="DateTimeOffset"/> is an instant, converted to UTC.
/// </remarks>
public sealed class TimeScale : ContinuousScale
{
    /// <summary>Gets or sets the start of the domain, or <see langword="null"/> to use <see cref="ContinuousScale.Minimum"/> or the earliest time of the data.</summary>
    public DateTimeOffset? Start { get; set; }

    /// <summary>Gets or sets the end of the domain, or <see langword="null"/> to use <see cref="ContinuousScale.Maximum"/> or the latest time of the data.</summary>
    public DateTimeOffset? End { get; set; }

    /// <summary>
    /// Gets or sets the time zone of the axis, or <see langword="null"/> for UTC: the ticks fall on its calendar (its
    /// midnights, its months...), and the labels show its times. The values are instants: use it with
    /// <see cref="DateTimeOffset"/> or UTC values, not with values that are already in a time zone.
    /// </summary>
    public TimeZoneInfo? TimeZone { get; set; }

    /// <summary>Gets or sets the format of the tick labels, whose argument is in <see cref="TimeZone"/>, or <see langword="null"/> for the default format. It takes precedence over <see cref="ContinuousScale.TickFormat"/>.</summary>
    public Func<DateTimeOffset, string>? TimeFormat { get; set; }
}
