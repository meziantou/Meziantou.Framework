using System.Diagnostics.CodeAnalysis;
using Meziantou.Framework.Temporal.Core;
using static Meziantou.Framework.Temporal.Core.TemporalOperations;
using CoreTimeZone = Meziantou.Framework.Temporal.Core.TemporalTimeZone;

namespace Meziantou.Framework.Temporal;

/// <summary>
/// A time zone: a named zone of the IANA time zone database embedded in the package (<c>Europe/Paris</c>), or a fixed
/// UTC offset (<c>+05:30</c>). The results do not depend on the time zones of the operating system. Two time zones are
/// equal when they have the same identifier, or when their identifiers are links to the same zone
/// (<c>Asia/Calcutta</c> and <c>Asia/Kolkata</c>). <see cref="FromTimeZoneInfo(TimeZoneInfo)"/> also creates custom
/// time zones from the rules of a <see cref="TimeZoneInfo"/> that is not in the database: their strings name them, but
/// cannot be parsed back, and two of them are equal when they have the same identifier and the same rules.
/// </summary>
public sealed class TemporalTimeZone : IEquatable<TemporalTimeZone>
{
    private readonly TimeZoneInfo? _timeZoneInfo;

    private TemporalTimeZone(CoreTimeZone value, TimeZoneInfo? timeZoneInfo = null, bool isCustom = false)
    {
        Value = value;
        _timeZoneInfo = timeZoneInfo;
        IsCustom = isCustom;
    }

    internal CoreTimeZone Value { get; }

    /// <summary>Gets whether the time zone uses the rules of a <see cref="TimeZoneInfo"/> that is not in the database: <see cref="Id"/> cannot be parsed back.</summary>
    internal bool IsCustom { get; }

    /// <summary>Gets the UTC time zone.</summary>
    public static TemporalTimeZone Utc { get; } = new(CoreTimeZone.Utc);

    /// <summary>Gets the time zone of the computer (<see cref="TimeZoneInfo.Local"/>).</summary>
    public static TemporalTimeZone Local => FromTimeZoneInfo(TimeZoneInfo.Local);

    /// <summary>Gets the release of the IANA time zone database embedded in the package (for example, <c>2026f</c>).</summary>
    public static string DatabaseVersion => TimeZoneDatabase.Default.Version;

    /// <summary>Gets the names of the zones and of the links of the IANA time zone database, sorted by ordinal.</summary>
    public static IReadOnlyList<string> AvailableIds => TimeZoneDatabase.Default.AvailableIdentifiers;

    /// <summary>Gets the identifier of the time zone: a name of the database, with the case of the database, or an offset such as <c>+05:30</c>.</summary>
    public string Id => Value.Identifier;

    /// <summary>Gets the identifier of the zone the identifier links to (<c>Asia/Kolkata</c> for <c>Asia/Calcutta</c>, <c>UTC</c> for <c>Etc/UTC</c>).</summary>
    public string PrimaryId => Value.PrimaryIdentifier;

    /// <summary>Gets whether the time zone is a fixed UTC offset.</summary>
    public bool IsOffset => Value.IsOffset;

    internal static TemporalTimeZone FromCore(CoreTimeZone value) => ReferenceEquals(value, CoreTimeZone.Utc) ? Utc : new TemporalTimeZone(value);

    /// <summary>Gets a time zone from a name of the IANA time zone database (ignoring the ASCII case) or a UTC offset (<c>+05:30</c>, <c>-08</c>).</summary>
    /// <exception cref="ArgumentOutOfRangeException">The identifier is not a time zone of the database or a valid offset.</exception>
    public static TemporalTimeZone FromId(string id)
    {
        if (TryFromId(id, out var timeZone))
            return timeZone;

        throw new ArgumentOutOfRangeException(nameof(id), id, "The time zone '" + id + "' is not supported");
    }

    /// <summary>Gets a time zone from a name of the IANA time zone database (ignoring the ASCII case) or a UTC offset.</summary>
    public static bool TryFromId([NotNullWhen(true)] string? id, [NotNullWhen(true)] out TemporalTimeZone? timeZone)
    {
        if (id is not null && TemporalParser.TryParseTimeZoneIdentifier(id, out var result))
        {
            if (result.IsOffset)
            {
                timeZone = new TemporalTimeZone(CoreTimeZone.FromOffset(result.OffsetMinutes));
                return true;
            }

            if (string.Equals(result.Name, "UTC", StringComparison.OrdinalIgnoreCase))
            {
                timeZone = Utc;
                return true;
            }

            if (TimeZoneDatabase.Default.TryGetTimeZone(result.Name!, out var record))
            {
                timeZone = new TemporalTimeZone(CoreTimeZone.FromNamed(record));
                return true;
            }
        }

        timeZone = null;
        return false;
    }

    /// <summary>Gets the time zone of a fixed UTC offset.</summary>
    /// <exception cref="ArgumentOutOfRangeException">The offset is not a whole number of minutes, or is not between -24 and +24 hours (exclusive).</exception>
    public static TemporalTimeZone FromOffset(TimeSpan offset)
    {
        if (offset.Ticks % TimeSpan.TicksPerMinute != 0 || offset <= TimeSpan.FromHours(-24) || offset >= TimeSpan.FromHours(24))
            throw new ArgumentOutOfRangeException(nameof(offset), offset, "The offset must be a whole number of minutes between -24 and +24 hours");

        return new TemporalTimeZone(CoreTimeZone.FromOffset((int)(offset.Ticks / TimeSpan.TicksPerMinute)));
    }

    /// <summary>
    /// Gets the time zone of a <see cref="TimeZoneInfo"/>: the zone of the database with the same identifier (IANA or
    /// Windows). A zone that is not in the database, such as a zone created by
    /// <see cref="TimeZoneInfo.CreateCustomTimeZone(string, TimeSpan, string, string)"/>, uses its own rules, or becomes
    /// an offset time zone when it has a fixed offset in whole minutes. The strings of a custom zone with rules end with
    /// its identifier, which <see cref="ZonedDateTime.Parse(string)"/> cannot read back (it reads an identifier such as
    /// <c>+01:00</c> as an offset time zone, without the rules), and the JSON converter of <see cref="ZonedDateTime"/>
    /// refuses to write them (<see cref="System.Text.Json.JsonException"/>).
    /// </summary>
    /// <remarks>
    /// The identifier alone selects a zone of the database: the rules of <paramref name="timeZone"/> are ignored, even when
    /// they are different, because the rules of an operating system can be less complete than the ones of the database. To
    /// use the rules of a custom <see cref="TimeZoneInfo"/>, give it an identifier that is not in the database.
    /// </remarks>
    public static TemporalTimeZone FromTimeZoneInfo(TimeZoneInfo timeZone)
    {
        var database = TimeZoneDatabase.Default;
        var id = timeZone.Id;
        if (string.Equals(id, "UTC", StringComparison.OrdinalIgnoreCase))
            return ReferenceEquals(timeZone, TimeZoneInfo.Utc) ? Utc : new TemporalTimeZone(CoreTimeZone.Utc, timeZone);

        if (database.TryGetTimeZone(id, out var record))
            return new TemporalTimeZone(CoreTimeZone.FromNamed(record), timeZone);

        if (database.TryGetIanaIdFromWindowsId(id, out var ianaId) && database.TryGetTimeZone(ianaId, out record))
            return new TemporalTimeZone(CoreTimeZone.FromNamed(record), timeZone);

        // A zone that is not in the database: its own rules, or an offset time zone when it has no daylight saving time
        record = TimeZoneInfoConverter.Convert(timeZone);
        if (TimeZoneInfoConverter.IsOffsetTimeZone(record) && record.Zone.GetOffsetSeconds(0) % 60 == 0)
            return new TemporalTimeZone(CoreTimeZone.FromOffset(record.Zone.GetOffsetSeconds(0) / 60), timeZone);

        return new TemporalTimeZone(CoreTimeZone.FromNamed(record), timeZone, isCustom: true);
    }

    /// <summary>Gets the time zone of a <see cref="TimeZoneInfo"/> (<see cref="FromTimeZoneInfo(TimeZoneInfo)"/>).</summary>
    public static implicit operator TemporalTimeZone(TimeZoneInfo timeZone) => FromTimeZoneInfo(timeZone);

    /// <summary>
    /// Gets a <see cref="TimeZoneInfo"/> of the time zone: the instance given to <see cref="FromTimeZoneInfo(TimeZoneInfo)"/>,
    /// a time zone of the operating system with the same identifier, or a custom time zone for an offset time zone. Its rules
    /// can differ from the ones of the database, which this time zone uses.
    /// </summary>
    /// <exception cref="TimeZoneNotFoundException">The operating system has no time zone with this identifier.</exception>
    public TimeZoneInfo ToTimeZoneInfo()
    {
        if (_timeZoneInfo is not null)
            return _timeZoneInfo;

        if (IsOffset)
        {
            var offset = TimeSpan.FromMinutes(Value.OffsetMinutes);
            return TimeZoneInfo.CreateCustomTimeZone(Id, offset, Id, Id);
        }

        if (PrimaryId == "UTC")
            return TimeZoneInfo.Utc;

        if (TimeZoneInfo.TryFindSystemTimeZoneById(Id, out var result) || TimeZoneInfo.TryFindSystemTimeZoneById(PrimaryId, out result))
            return result;

        throw new TimeZoneNotFoundException("The operating system has no time zone '" + Id + "'");
    }

    /// <summary>Gets the offset from UTC of the time zone at an instant.</summary>
    public TimeSpan GetOffset(Instant instant) => TimeSpan.FromTicks(GetOffsetNanosecondsFor(Value, instant.EpochNanoseconds) / 100);

    /// <summary>Gets the first instant after <paramref name="instant"/> at which the offset or the name of the time zone changes, or <see langword="null"/> when there is none.</summary>
    public Instant? GetNextTransition(Instant instant)
    {
        if (Value.Zone is not { } zone)
            return null;

        return GetNamedTimeZoneNextTransition(zone, instant.EpochNanoseconds) is { } result ? Instant.FromEpochNanosecondsUnchecked(result) : null;
    }

    /// <summary>Gets the last instant before <paramref name="instant"/> at which the offset or the name of the time zone changes, or <see langword="null"/> when there is none.</summary>
    public Instant? GetPreviousTransition(Instant instant)
    {
        if (Value.Zone is not { } zone)
            return null;

        return GetNamedTimeZonePreviousTransition(zone, instant.EpochNanoseconds) is { } result ? Instant.FromEpochNanosecondsUnchecked(result) : null;
    }

    /// <summary>
    /// Gets the instants at which the clocks of the time zone show a date and time: none when the time is skipped (a gap,
    /// such as the start of daylight saving time), one, or two when the time is repeated (a fold), sorted.
    /// </summary>
    public IReadOnlyList<Instant> GetPossibleInstants(PlainDateTime dateTime)
    {
        var isoDateTime = dateTime.IsoDateTime;
        if (!IsoDateTimeWithinLimits(isoDateTime))
            throw new ArgumentOutOfRangeException(nameof(dateTime), dateTime, "The date and time is outside the range of Temporal");

        var possible = GetPossibleEpochNanoseconds(Value, isoDateTime);
        var result = new Instant[possible.Count];
        for (var i = 0; i < result.Length; i++)
        {
            result[i] = Instant.FromEpochNanosecondsUnchecked(possible[i]);
        }

        return result;
    }

    /// <inheritdoc />
    public bool Equals([NotNullWhen(true)] TemporalTimeZone? other) => other is not null && TimeZoneEquals(Value, other.Value);

    /// <inheritdoc />
    public override bool Equals([NotNullWhen(true)] object? obj) => Equals(obj as TemporalTimeZone);

    /// <inheritdoc />
    public override int GetHashCode() => IsOffset ? StringComparer.Ordinal.GetHashCode(Id) : StringComparer.OrdinalIgnoreCase.GetHashCode(PrimaryId);

    /// <summary>Gets the identifier of the time zone.</summary>
    public override string ToString() => Id;

    /// <summary>Determines whether two time zones are equal.</summary>
    public static bool operator ==(TemporalTimeZone? left, TemporalTimeZone? right) => left is null ? right is null : left.Equals(right);

    /// <summary>Determines whether two time zones are different.</summary>
    public static bool operator !=(TemporalTimeZone? left, TemporalTimeZone? right) => !(left == right);
}
