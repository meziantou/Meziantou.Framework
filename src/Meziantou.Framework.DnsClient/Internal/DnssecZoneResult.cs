using Meziantou.Framework.DnsClient.Response;
using Meziantou.Framework.DnsClient.Response.Records;

namespace Meziantou.Framework.DnsClient.Internal;

/// <summary>The zone that contains a name, as the chain of trust tells: its validated keys, the proof that it is unsigned, or the reason why neither is known.</summary>
internal sealed class DnssecZoneResult
{
    private DnssecZoneResult(DnssecValidationStatus status, IReadOnlyList<DnssecValidationIssue> issues, IReadOnlyList<DnsDnskeyRecord> keys, string zoneName, DateTimeOffset expiresAt)
    {
        Status = status;
        Issues = issues;
        Keys = keys;
        ZoneName = zoneName;
        ExpiresAt = expiresAt;
    }

    public DnssecValidationStatus Status { get; }

    /// <summary>Gets the normalized name of the apex of the zone whose keys these are, when the status is Secure.</summary>
    public string ZoneName { get; }

    public IReadOnlyList<DnssecValidationIssue> Issues { get; }

    public IReadOnlyList<DnsDnskeyRecord> Keys { get; }

    /// <summary>
    /// Gets when the first of the records the result rests on expires, all the zones above included. Only meaningful for
    /// the Secure and Insecure results: the other ones are not kept.
    /// </summary>
    public DateTimeOffset ExpiresAt { get; }

    public static DnssecZoneResult Secure(string zoneName, IReadOnlyList<DnsDnskeyRecord> keys, DateTimeOffset expiresAt) => new(DnssecValidationStatus.Secure, [], keys, zoneName, expiresAt);

    public static DnssecZoneResult Insecure(DnssecValidationIssue issue, DateTimeOffset expiresAt) => new(DnssecValidationStatus.Insecure, [issue], [], "", expiresAt);

    public static DnssecZoneResult Bogus(DnssecValidationIssue issue) => new(DnssecValidationStatus.Bogus, [issue], [], "", DateTimeOffset.MinValue);

    public static DnssecZoneResult Indeterminate(DnssecValidationIssue issue) => new(DnssecValidationStatus.Indeterminate, [issue], [], "", DateTimeOffset.MinValue);

    public static DnssecZoneResult From(DnssecValidationStatus status, IReadOnlyList<DnssecValidationIssue> issues, DateTimeOffset expiresAt = default) => new(status, issues, [], "", expiresAt);

    public DnssecZoneResult WithExpiration(DateTimeOffset expiresAt) => new(Status, Issues, Keys, ZoneName, expiresAt);
}
