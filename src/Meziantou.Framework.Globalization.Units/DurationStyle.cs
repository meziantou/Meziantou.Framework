namespace Meziantou.Framework.Globalization;

/// <summary>The style of the durations.</summary>
#pragma warning disable CA1720 // Identifier contains type name: the names are the styles of ECMA-402 (long, short, narrow, digital)
public enum DurationStyle
{
    /// <summary>The abbreviated names of the units: "1 hr, 30 min".</summary>
    Short,

    /// <summary>The names of the units in full: "1 hour, 30 minutes".</summary>
    Long,

    /// <summary>The shortest names of the units: "1h 30m".</summary>
    Narrow,

    /// <summary>The time as a clock shows it: "1:30:00".</summary>
    Digital,
}
#pragma warning restore CA1720
