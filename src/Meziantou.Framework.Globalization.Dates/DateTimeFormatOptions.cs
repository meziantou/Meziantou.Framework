namespace Meziantou.Framework.Globalization;

/// <summary>
/// The fields to display and the time zone of a <see cref="DateTimeFormatter"/>, as the options of
/// <c>Intl.DateTimeFormat</c>. Set <see cref="DateStyle"/> or <see cref="TimeStyle"/> to use a format of the locale, or
/// the fields to display: the locale then chooses their order, their separators and the words around them. When no style
/// and no field is set, the dates are displayed with their year, month and day.
/// </summary>
public sealed record DateTimeFormatOptions
{
    /// <summary>Gets the format of the date of the locale. It cannot be combined with the fields.</summary>
    public DateTimeStyle? DateStyle { get; init; }

    /// <summary>Gets the format of the time of the locale. It cannot be combined with the fields.</summary>
    public DateTimeStyle? TimeStyle { get; init; }

    /// <summary>Gets the way the day of the week is displayed, or <see langword="null"/> to hide it.</summary>
    public DateTimeTextWidth? Weekday { get; init; }

    /// <summary>Gets the way the era is displayed ("AD"), or <see langword="null"/> to hide it.</summary>
    public DateTimeTextWidth? Era { get; init; }

    /// <summary>Gets the way the year is displayed, or <see langword="null"/> to hide it.</summary>
    public DateTimeNumericDisplay? Year { get; init; }

    /// <summary>Gets the way the month is displayed, or <see langword="null"/> to hide it.</summary>
    public MonthDisplay? Month { get; init; }

    /// <summary>Gets the way the day of the month is displayed, or <see langword="null"/> to hide it.</summary>
    public DateTimeNumericDisplay? Day { get; init; }

    /// <summary>Gets the way the period of the day is displayed ("in the morning"), or <see langword="null"/> to hide it.</summary>
    public DateTimeTextWidth? DayPeriod { get; init; }

    /// <summary>Gets the way the hour is displayed, or <see langword="null"/> to hide it.</summary>
    public DateTimeNumericDisplay? Hour { get; init; }

    /// <summary>Gets the way the minute is displayed, or <see langword="null"/> to hide it.</summary>
    public DateTimeNumericDisplay? Minute { get; init; }

    /// <summary>Gets the way the second is displayed, or <see langword="null"/> to hide it.</summary>
    public DateTimeNumericDisplay? Second { get; init; }

    /// <summary>Gets the number of digits of the fraction of the second, from 1 to 3, or <see langword="null"/> to hide it.</summary>
    public int? FractionalSecondDigits { get; init; }

    /// <summary>Gets the way the time zone is displayed, or <see langword="null"/> to hide it.</summary>
    public TimeZoneNameDisplay? TimeZoneName { get; init; }

    /// <summary>
    /// Gets the hour cycle, or <see langword="null"/> for the <c>hc</c> keyword of the locale (<c>en-US-u-hc-h23</c>), else the
    /// preferred hour cycle of the locale.
    /// </summary>
    public HourCycle? HourCycle { get; init; }

    /// <summary>
    /// Gets the time zone of the instants: an identifier of the IANA time zone database (<c>Europe/Paris</c>, <c>UTC</c>), or an
    /// offset (<c>+05:30</c>). When it is <see langword="null"/>, an instant is displayed in its own offset
    /// (<see cref="DateTimeOffset.Offset"/>).
    /// </summary>
    public string? TimeZone { get; init; }
}
