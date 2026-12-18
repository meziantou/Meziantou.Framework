namespace Meziantou.Framework.Temporal.Core;

/// <summary>
/// An available time zone identifier: an offset time zone (e.g. "+05:30") or an available named time zone of the IANA
/// time zone database (the identifier keeps the case of the database, links are not canonicalized).
/// </summary>
internal sealed class TemporalTimeZone : CldrTimeZone
{
    private static TemporalTimeZone? s_utc;

    private TemporalTimeZone(string identifier, int offsetMinutes, NamedTimeZone? zone, string primaryIdentifier)
        : base(identifier, offsetMinutes, zone, primaryIdentifier)
    {
    }

    public static TemporalTimeZone Utc => s_utc ??= FromNamed(TimeZoneDatabase.Default.TryGetTimeZone("UTC", out var record) ? record : throw new InvalidOperationException("The time zone database does not contain UTC"));

    public static new TemporalTimeZone FromOffset(int offsetMinutes) => new(TemporalOperations.FormatOffsetTimeZoneIdentifier(offsetMinutes), offsetMinutes, zone: null, TemporalOperations.FormatOffsetTimeZoneIdentifier(offsetMinutes));

    public static new TemporalTimeZone FromNamed(TimeZoneIdentifier record) => new(record.Identifier, 0, record.Zone, record.PrimaryIdentifier);
}
