using System.Diagnostics.CodeAnalysis;
using Meziantou.Framework.Temporal.Core;

namespace Meziantou.Framework.Temporal;

/// <summary>
/// A calendar system of ECMA-402: the ISO 8601 calendar, or a calendar that gives other years, months and days to the
/// same dates (Gregorian, Hebrew, Chinese, Japanese...). The instances are compared by their identifier.
/// </summary>
public sealed class TemporalCalendar : IEquatable<TemporalCalendar>
{
    private static readonly string[] CanonicalIds = ["buddhist", "chinese", "coptic", "dangi", "ethioaa", "ethiopic", "gregory", "hebrew", "indian", "islamic-civil", "islamic-tbla", "islamic-umalqura", "iso8601", "japanese", "persian", "roc"];
    private static readonly TemporalCalendar[] Instances = CreateInstances();

    private TemporalCalendar(string id)
    {
        Id = id;
    }

    /// <summary>Gets the ISO 8601 calendar (<c>iso8601</c>): the proleptic Gregorian calendar with ISO week numbers. It is the calendar of the values created without a calendar.</summary>
    public static TemporalCalendar Iso8601 => Instances[12];

    /// <summary>Gets the Buddhist calendar (<c>buddhist</c>).</summary>
    public static TemporalCalendar Buddhist => Instances[0];

    /// <summary>Gets the traditional Chinese calendar (<c>chinese</c>).</summary>
    public static TemporalCalendar Chinese => Instances[1];

    /// <summary>Gets the Coptic calendar (<c>coptic</c>).</summary>
    public static TemporalCalendar Coptic => Instances[2];

    /// <summary>Gets the traditional Korean calendar (<c>dangi</c>).</summary>
    public static TemporalCalendar Dangi => Instances[3];

    /// <summary>Gets the Ethiopic calendar with the Amete Alem era (<c>ethioaa</c>).</summary>
    public static TemporalCalendar EthiopicAmeteAlem => Instances[4];

    /// <summary>Gets the Ethiopic calendar with the Amete Mihret era (<c>ethiopic</c>).</summary>
    public static TemporalCalendar Ethiopic => Instances[5];

    /// <summary>Gets the Gregorian calendar with the eras BCE and CE (<c>gregory</c>).</summary>
    public static TemporalCalendar Gregorian => Instances[6];

    /// <summary>Gets the Hebrew calendar (<c>hebrew</c>).</summary>
    public static TemporalCalendar Hebrew => Instances[7];

    /// <summary>Gets the Indian national calendar (<c>indian</c>).</summary>
    public static TemporalCalendar Indian => Instances[8];

    /// <summary>Gets the tabular Islamic calendar, civil epoch (<c>islamic-civil</c>).</summary>
    public static TemporalCalendar IslamicCivil => Instances[9];

    /// <summary>Gets the tabular Islamic calendar, astronomical epoch (<c>islamic-tbla</c>).</summary>
    public static TemporalCalendar IslamicTbla => Instances[10];

    /// <summary>Gets the Islamic calendar of Saudi Arabia (<c>islamic-umalqura</c>).</summary>
    public static TemporalCalendar IslamicUmmAlQura => Instances[11];

    /// <summary>Gets the Japanese calendar, with the eras of the emperors (<c>japanese</c>).</summary>
    public static TemporalCalendar Japanese => Instances[13];

    /// <summary>Gets the Persian calendar (<c>persian</c>).</summary>
    public static TemporalCalendar Persian => Instances[14];

    /// <summary>Gets the calendar of the Republic of China (<c>roc</c>).</summary>
    public static TemporalCalendar Roc => Instances[15];

    /// <summary>Gets the identifiers of the supported calendars, sorted by ordinal.</summary>
    public static IReadOnlyList<string> AvailableIds { get; } = Array.AsReadOnly(CanonicalIds);

    /// <summary>Gets the canonical identifier of the calendar (BCP 47 calendar type, such as <c>hebrew</c> or <c>iso8601</c>).</summary>
    public string Id { get; }

    /// <summary>Gets a calendar from its identifier or one of its aliases (<c>ethiopic-amete-alem</c>, <c>islamicc</c>), ignoring the ASCII case.</summary>
    /// <exception cref="ArgumentOutOfRangeException">The calendar is not supported.</exception>
    public static TemporalCalendar FromId(string id)
    {
        ArgumentNullException.ThrowIfNull(id);
        if (TryFromId(id, out var calendar))
            return calendar;

        throw new ArgumentOutOfRangeException(nameof(id), id, "The calendar '" + id + "' is not supported");
    }

    /// <summary>Gets a calendar from its identifier or one of its aliases, ignoring the ASCII case.</summary>
    public static bool TryFromId([NotNullWhen(true)] string? id, [NotNullWhen(true)] out TemporalCalendar? calendar)
    {
        if (id is not null && TemporalCalendars.TryGet(id, out var temporalCalendar))
        {
            calendar = FromCanonicalId(temporalCalendar.Id);
            return true;
        }

        calendar = null;
        return false;
    }

    /// <summary>Gets the instance of a canonical identifier ([[Calendar]] slot of the shared operations).</summary>
    internal static TemporalCalendar FromCanonicalId(string id)
    {
        var index = Array.BinarySearch(CanonicalIds, id, StringComparer.Ordinal);
        return Instances[index];
    }

    /// <inheritdoc />
    public bool Equals([NotNullWhen(true)] TemporalCalendar? other) => other is not null && string.Equals(Id, other.Id, StringComparison.Ordinal);

    /// <inheritdoc />
    public override bool Equals([NotNullWhen(true)] object? obj) => Equals(obj as TemporalCalendar);

    /// <inheritdoc />
    public override int GetHashCode() => StringComparer.Ordinal.GetHashCode(Id);

    /// <summary>Gets the identifier of the calendar.</summary>
    public override string ToString() => Id;

    /// <summary>Determines whether two calendars are the same.</summary>
    public static bool operator ==(TemporalCalendar? left, TemporalCalendar? right) => left is null ? right is null : left.Equals(right);

    /// <summary>Determines whether two calendars are different.</summary>
    public static bool operator !=(TemporalCalendar? left, TemporalCalendar? right) => !(left == right);

    private static TemporalCalendar[] CreateInstances()
    {
        var result = new TemporalCalendar[CanonicalIds.Length];
        for (var i = 0; i < result.Length; i++)
        {
            // The ISO 8601 calendar uses the instance of the constant: the shared operations compare it by reference
            result[i] = new TemporalCalendar(CanonicalIds[i] == TemporalOperations.IsoCalendar ? TemporalOperations.IsoCalendar : CanonicalIds[i]);
        }

        return result;
    }
}
