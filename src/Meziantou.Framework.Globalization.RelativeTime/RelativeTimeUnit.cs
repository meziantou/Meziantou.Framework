namespace Meziantou.Framework.Globalization;

/// <summary>The units of the relative times.</summary>
public enum RelativeTimeUnit
{
    /// <summary>Seconds: "in 5 seconds".</summary>
    Second,

    /// <summary>Minutes: "5 minutes ago".</summary>
    Minute,

    /// <summary>Hours: "in 2 hours".</summary>
    Hour,

    /// <summary>Days: "in 3 days", "yesterday".</summary>
    Day,

    /// <summary>Weeks: "2 weeks ago", "next week".</summary>
    Week,

    /// <summary>Months: "in 6 months", "last month".</summary>
    Month,

    /// <summary>Quarters: "in 1 quarter", "this quarter".</summary>
    Quarter,

    /// <summary>Years: "10 years ago", "next year".</summary>
    Year,
}
