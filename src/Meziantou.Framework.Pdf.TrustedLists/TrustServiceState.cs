using System.Security.Cryptography.X509Certificates;

namespace Meziantou.Framework.Pdf.TrustedLists;

/// <summary>
/// The information of a trust service from a time (ETSI TS 119 612, 5.5): the current one, or an instance of its history,
/// with the certificates and the key identifiers (<c>X509SKI</c>) that identified the service then. An instance of the
/// history has key identifiers, and usually no certificate (5.6.3).
/// </summary>
internal sealed record TrustServiceState(string ServiceType, string Status, DateTimeOffset? StatusStartingTime, string? ServiceName, List<string> AdditionalInformation, List<TrustServiceQualification> Qualifications, List<X509Certificate2> Certificates, List<byte[]> KeyIdentifiers)
{
    /// <summary>Whether a certificate of the service identifies it in this state: it has the name and the key of a certificate of the state, or one of its key identifiers.</summary>
    public bool IsIdentifiedBy(X509Certificate2 certificate)
    {
        if (Certificates.Exists(item => CertificateHelpers.HaveSameIdentity(item, certificate)))
            return true;

        if (KeyIdentifiers.Count == 0)
            return false;

        var identifier = CertificateHelpers.GetKeyIdentifier(certificate);
        return KeyIdentifiers.Exists(item => item.AsSpan().SequenceEqual(identifier.Span));
    }
}
