using System.Runtime.InteropServices;

namespace Meziantou.Framework.Scheduling;

/// <summary>Represents a day of the week with an optional ordinal position for recurrence rules.</summary>
[StructLayout(LayoutKind.Auto)]
public readonly record struct ByDay
{
    /// <summary>Initializes a new instance of the <see cref="ByDay"/> struct with the specified day of the week.</summary>
    /// <param name="dayOfWeek">The day of the week.</param>
    public ByDay(DayOfWeek dayOfWeek)
        : this(dayOfWeek, ordinal: null)
    {
    }

    /// <summary>Initializes a new instance of the <see cref="ByDay"/> struct with the specified day of the week and ordinal position.</summary>
    /// <param name="dayOfWeek">The day of the week.</param>
    /// <param name="ordinal">The ordinal position (e.g., 1 for first, -1 for last).</param>
    public ByDay(DayOfWeek dayOfWeek, int? ordinal)
    {
        DayOfWeek = dayOfWeek;
        Ordinal = ordinal;
    }

    /// <summary>Gets the day of the week.</summary>
    public DayOfWeek DayOfWeek { get; }

    /// <summary>Gets the ordinal position within the month or year: 2 for the second one, -1 for the last one, or <see langword="null"/> for every one.</summary>
    public int? Ordinal { get; }

    /// <inheritdoc />
    public override string ToString()
    {
        // The RFC 5545 grammar writes the ordinal with an ASCII sign, whatever the current culture
        var dayOfWeek = Utilities.DayOfWeekToString(DayOfWeek);
        return Ordinal is { } ordinal ? ordinal.ToString(CultureInfo.InvariantCulture) + dayOfWeek : dayOfWeek;
    }
}
