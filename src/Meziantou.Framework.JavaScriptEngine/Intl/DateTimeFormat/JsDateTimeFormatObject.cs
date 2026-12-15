namespace Meziantou.Framework.JavaScriptEngine.Intl;

/// <summary>An Intl.DateTimeFormat instance: an ordinary object with the [[InitializedDateTimeFormat]] internal slot.</summary>
internal sealed class JsDateTimeFormatObject(JsObject prototype) : JsObject(prototype, ObjectClass.Intl)
{
    /// <summary>Gets the options that the shared formatting algorithms read.</summary>
    public DateTimeFormatContext Context { get; } = new();

    /// <summary>[[Locale]]</summary>
    public string Locale { get => Context.Locale; set => Context.Locale = value; }

    /// <summary>Gets or sets the data of the locale and the calendar.</summary>
    public DateTimeLocaleData Data { get => Context.Data; set => Context.Data = value; }

    /// <summary>[[Calendar]]</summary>
    public string Calendar { get => Context.Calendar; set => Context.Calendar = value; }

    /// <summary>[[NumberingSystem]]</summary>
    public string NumberingSystem { get => Context.NumberingSystem; set => Context.NumberingSystem = value; }

    /// <summary>[[TimeZone]]: the identifier (an available named time zone identifier, as cased in the database, or an offset).</summary>
    public string TimeZoneIdentifier { get => Context.TimeZoneIdentifier; set => Context.TimeZoneIdentifier = value; }

    /// <summary>Gets or sets the time zone of [[TimeZone]].</summary>
    public TemporalTimeZone TimeZone { get => (TemporalTimeZone)Context.TimeZone; set => Context.TimeZone = value; }

    /// <summary>[[HourCycle]]</summary>
    public string? HourCycle { get => Context.HourCycle; set => Context.HourCycle = value; }

    /// <summary>[[DateStyle]]</summary>
    public string? DateStyle { get; set; }

    /// <summary>[[TimeStyle]]</summary>
    public string? TimeStyle { get; set; }

    /// <summary>[[DateTimeFormat]]</summary>
    public DateTimeFormatRecord Format { get; set; } = null!;

    /// <summary>[[TemporalPlainDateFormat]]</summary>
    public DateTimeFormatRecord? PlainDateFormat { get; set; }

    /// <summary>[[TemporalPlainYearMonthFormat]]</summary>
    public DateTimeFormatRecord? PlainYearMonthFormat { get; set; }

    /// <summary>[[TemporalPlainMonthDayFormat]]</summary>
    public DateTimeFormatRecord? PlainMonthDayFormat { get; set; }

    /// <summary>[[TemporalPlainTimeFormat]]</summary>
    public DateTimeFormatRecord? PlainTimeFormat { get; set; }

    /// <summary>[[TemporalPlainDateTimeFormat]]</summary>
    public DateTimeFormatRecord PlainDateTimeFormat { get; set; } = null!;

    /// <summary>[[TemporalInstantFormat]]</summary>
    public DateTimeFormatRecord InstantFormat { get; set; } = null!;

    /// <summary>[[BoundFormat]]</summary>
    public JsFunction? BoundFormat { get; set; }
}
