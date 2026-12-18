using System.Diagnostics.CodeAnalysis;
using System.Runtime.InteropServices;

namespace Meziantou.Framework.Temporal;

/// <summary>
/// The date from which <see cref="Duration.Round(DurationRoundingOptions)"/>, <see cref="Duration.Total"/> and
/// <see cref="Duration.Compare"/> measure years, months, weeks and days (<c>relativeTo</c>): none, a
/// <see cref="Temporal.PlainDate"/> (days are 24 hours), or a <see cref="Temporal.ZonedDateTime"/> (days follow the time zone).
/// A <see cref="PlainDateTime"/> converts to its date.
/// </summary>
[StructLayout(LayoutKind.Auto)]
public readonly struct DurationRelativeTo : IEquatable<DurationRelativeTo>
{
    private DurationRelativeTo(PlainDate? plainDate, ZonedDateTime? zonedDateTime)
    {
        PlainDate = plainDate;
        ZonedDateTime = zonedDateTime;
    }

    /// <summary>Gets the plain date, or <see langword="null"/>.</summary>
    public PlainDate? PlainDate { get; }

    /// <summary>Gets the zoned date and time, or <see langword="null"/>.</summary>
    public ZonedDateTime? ZonedDateTime { get; }

    /// <summary>Gets whether no date is set.</summary>
    public bool IsEmpty => PlainDate is null && ZonedDateTime is null;

    /// <summary>Measures from a plain date: days are 24 hours.</summary>
    public static DurationRelativeTo FromPlainDate(PlainDate value) => new(value, null);

    /// <summary>Measures from the date of a plain date and time: days are 24 hours.</summary>
    public static DurationRelativeTo FromPlainDateTime(PlainDateTime value) => new(value.ToPlainDate(), null);

    /// <summary>Measures from a zoned date and time: days follow the time zone.</summary>
    public static DurationRelativeTo FromZonedDateTime(ZonedDateTime value) => new(null, value);

    /// <summary>Measures from a plain date (<see cref="FromPlainDate"/>).</summary>
    public static implicit operator DurationRelativeTo(PlainDate value) => FromPlainDate(value);

    /// <summary>Measures from the date of a plain date and time (<see cref="FromPlainDateTime"/>).</summary>
    public static implicit operator DurationRelativeTo(PlainDateTime value) => FromPlainDateTime(value);

    /// <summary>Measures from a zoned date and time (<see cref="FromZonedDateTime"/>).</summary>
    public static implicit operator DurationRelativeTo(ZonedDateTime value) => FromZonedDateTime(value);

    /// <inheritdoc />
    public bool Equals(DurationRelativeTo other) => Nullable.Equals(PlainDate, other.PlainDate) && Nullable.Equals(ZonedDateTime, other.ZonedDateTime);

    /// <inheritdoc />
    public override bool Equals([NotNullWhen(true)] object? obj) => obj is DurationRelativeTo other && Equals(other);

    /// <inheritdoc />
    public override int GetHashCode() => HashCode.Combine(PlainDate, ZonedDateTime);

    /// <inheritdoc />
    public override string ToString() => PlainDate?.ToString() ?? ZonedDateTime?.ToString() ?? "";

    /// <summary>Determines whether two values are equal.</summary>
    public static bool operator ==(DurationRelativeTo left, DurationRelativeTo right) => left.Equals(right);

    /// <summary>Determines whether two values are different.</summary>
    public static bool operator !=(DurationRelativeTo left, DurationRelativeTo right) => !left.Equals(right);
}
