namespace Meziantou.Framework.Globalization;

/// <summary>The way a numeric field of a date or a time is displayed.</summary>
public enum DateTimeNumericDisplay
{
    /// <summary>The number without padding ("3", "2026").</summary>
    Numeric,

    /// <summary>Two digits ("03", "26" for the year 2026).</summary>
    TwoDigit,
}
