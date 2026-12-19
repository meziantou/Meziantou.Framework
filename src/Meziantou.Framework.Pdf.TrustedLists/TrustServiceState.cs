using System.Security.Cryptography.X509Certificates;

namespace Meziantou.Framework.Pdf.TrustedLists;

/// <summary>
/// The information of a trust service from a time (ETSI TS 119 612, 5.5): the current one, or an instance of its history,
/// with the certificates that identified the service then.
/// </summary>
internal sealed record TrustServiceState(string ServiceType, string Status, DateTimeOffset? StatusStartingTime, string? ServiceName, List<string> AdditionalInformation, List<TrustServiceQualification> Qualifications, List<X509Certificate2> Certificates);
