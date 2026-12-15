namespace Meziantou.Framework.Globalization.Cldr;

/// <summary>
/// The resolved options of a date-time format that the formatting algorithms read (the internal slots of an
/// Intl.DateTimeFormat instance): the locale, the calendar, the numbering system, the time zone and the hour cycle.
/// </summary>
internal sealed class DateTimeFormatContext
{
    private string[]? _digits;
    private string? _timeSeparator;
    private string? _decimalSeparator;

    /// <summary>[[Locale]]</summary>
    public string Locale { get; set; } = "";

    /// <summary>Gets or sets the data of the locale and the calendar.</summary>
    public DateTimeLocaleData Data { get; set; } = null!;

    /// <summary>[[Calendar]]</summary>
    public string Calendar { get; set; } = "gregory";

    /// <summary>[[NumberingSystem]]</summary>
    public string NumberingSystem { get; set; } = "latn";

    /// <summary>[[TimeZone]]: the identifier (an available named time zone identifier, as cased in the database, or an offset).</summary>
    public string TimeZoneIdentifier { get; set; } = "UTC";

    /// <summary>Gets or sets the time zone of [[TimeZone]].</summary>
    public CldrTimeZone TimeZone { get; set; } = null!;

    /// <summary>[[HourCycle]]</summary>
    public string? HourCycle { get; set; }

    /// <summary>Gets the digits of the numbering system (0 to 9), or null for "latn".</summary>
    public string[]? Digits
    {
        get
        {
            if (NumberingSystem is "latn")
                return null;

            return _digits ??= DateTimeFormatter.GetDigitStrings(CldrSource.Supplemental.GetNumberingSystemDigits(NumberingSystem));
        }
    }

    /// <summary>Gets the decimal separator of the numbering system (between the seconds and the fractional seconds).</summary>
    public string DecimalSeparator => _decimalSeparator ??= Data.Locale.GetNumberSymbols(NumberingSystem).Decimal is { Length: > 0 } separator ? separator : ".";

    /// <summary>Gets the time separator of the numbering system.</summary>
    public string TimeSeparator => _timeSeparator ??= Data.Locale.GetNumberSymbols(NumberingSystem).TimeSeparator is { Length: > 0 } separator ? separator : ":";
}
