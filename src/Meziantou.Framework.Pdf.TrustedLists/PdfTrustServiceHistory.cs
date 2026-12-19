using System.Security.Cryptography.X509Certificates;

namespace Meziantou.Framework.Pdf.TrustedLists;

/// <summary>A previous status of a trust service (ETSI TS 119 612, 5.6): it applied from its starting time to the starting time of the next one.</summary>
/// <param name="ServiceType">The type of the service.</param>
/// <param name="Status">The status of the service.</param>
/// <param name="StatusStartingTime">The time the status started.</param>
/// <param name="ServiceName">The name of the service, or <see langword="null"/>.</param>
/// <param name="Certificates">The certificates that identified the service then (<c>ServiceDigitalIdentity</c>).</param>
public sealed record PdfTrustServiceHistory(string ServiceType, string Status, DateTimeOffset? StatusStartingTime, string? ServiceName, IReadOnlyList<X509Certificate2> Certificates);
