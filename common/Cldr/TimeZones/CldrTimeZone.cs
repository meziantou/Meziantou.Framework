using System.Globalization;

namespace Meziantou.Framework.Globalization.Cldr;

/// <summary>
/// A time zone of the formats: an offset time zone (e.g. "+05:30") or a named time zone of the time zone database (the
/// identifier keeps the case of the database, links are not canonicalized).
/// </summary>
internal class CldrTimeZone
{
    protected CldrTimeZone(string identifier, int offsetMinutes, NamedTimeZone? zone, string primaryIdentifier)
    {
        Identifier = identifier;
        OffsetMinutes = offsetMinutes;
        Zone = zone;
        PrimaryIdentifier = primaryIdentifier;
    }

    /// <summary>Gets the identifier, in normalized format.</summary>
    public string Identifier { get; }

    /// <summary>Gets the offset of an offset time zone, in minutes.</summary>
    public int OffsetMinutes { get; }

    /// <summary>Gets the zone of a named time zone, or null for an offset time zone.</summary>
    public NamedTimeZone? Zone { get; }

    /// <summary>Gets the primary identifier of a named time zone (the identifier for an offset time zone).</summary>
    public string PrimaryIdentifier { get; }

    public bool IsOffset => Zone is null;

    public static CldrTimeZone FromOffset(int offsetMinutes) => new(FormatOffsetIdentifier(offsetMinutes), offsetMinutes, zone: null, FormatOffsetIdentifier(offsetMinutes));

    public static CldrTimeZone FromNamed(TimeZoneIdentifier record) => new(record.Identifier, 0, record.Zone, record.PrimaryIdentifier);

    /// <summary>Gets the identifier of an offset time zone ("+05:30", "-08:00").</summary>
    public static string FormatOffsetIdentifier(int offsetMinutes)
    {
        var absoluteMinutes = Math.Abs(offsetMinutes);
        return string.Create(CultureInfo.InvariantCulture, $"{(offsetMinutes >= 0 ? '+' : '-')}{absoluteMinutes / 60:00}:{absoluteMinutes % 60:00}");
    }

    /// <inheritdoc/>
    public override string ToString() => Identifier;
}
