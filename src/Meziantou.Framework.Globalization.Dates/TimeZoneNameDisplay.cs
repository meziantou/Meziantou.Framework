namespace Meziantou.Framework.Globalization;

/// <summary>The way the time zone of a date is displayed.</summary>
#pragma warning disable CA1720 // Identifier contains type name: the names are the ones of Intl.DateTimeFormat (short, long, shortOffset...)
public enum TimeZoneNameDisplay
{
    /// <summary>The abbreviated name of the time zone when the locale has one, else the offset ("PST", "GMT+1").</summary>
    Short,

    /// <summary>The full name of the time zone ("Pacific Standard Time", "Central European Standard Time").</summary>
    Long,

    /// <summary>The offset from GMT, short ("GMT-8", "GMT+5:30").</summary>
    ShortOffset,

    /// <summary>The offset from GMT, long ("GMT-08:00", "GMT+05:30").</summary>
    LongOffset,

    /// <summary>The abbreviated name of the time zone without daylight saving time when the locale has one, else its location ("PT", "France Time").</summary>
    ShortGeneric,

    /// <summary>The full name of the time zone without daylight saving time ("Pacific Time", "Central European Time").</summary>
    LongGeneric,
}
#pragma warning restore CA1720
