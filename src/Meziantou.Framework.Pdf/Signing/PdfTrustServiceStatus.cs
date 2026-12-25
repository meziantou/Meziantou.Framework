using System.Security.Cryptography.X509Certificates;

namespace Meziantou.Framework.Pdf.Signing;

/// <summary>
/// A trust service that issued a certificate, as an <see cref="IPdfTrustServiceProvider"/> found it, and its status at the
/// time the certificate is checked at: a certificate authority or a time stamp authority of a trusted list (ETSI TS 119 612).
/// </summary>
public sealed class PdfTrustServiceStatus
{
    /// <summary>Gets the certificates of the service that the chains are built to: <see cref="PdfSignatureVerifier"/> trusts them when <see cref="IsGranted"/> is <see langword="true"/>.</summary>
    public IReadOnlyList<X509Certificate2> TrustAnchors { get; init; } = [];

    /// <summary>Gets a value indicating whether the status of the service is granted (or under supervision, accredited) at the time: a withdrawn service is not trusted.</summary>
    public bool IsGranted { get; init; }

    /// <summary>
    /// Gets a value indicating whether the certificate is a qualified certificate for electronic signatures, as the
    /// service and its qualifications say: a qualified certificate authority (<c>CA/QC</c>) whose status is granted at the
    /// time, and was when the certificate was issued. For the certificate of a time stamp authority, a qualified time stamp
    /// authority (<c>TSA/QTST</c>) whose status is granted at the time.
    /// </summary>
    public bool IsQualified { get; init; }

    /// <summary>Gets the type of the service, such as <c>http://uri.etsi.org/TrstSvc/Svctype/CA/QC</c> for a qualified certificate authority.</summary>
    public required string ServiceType { get; init; }

    /// <summary>Gets the status of the service at the time, such as <c>http://uri.etsi.org/TrstSvc/TrustedList/Svcstatus/granted</c>.</summary>
    public required string Status { get; init; }

    /// <summary>Gets the time the status started.</summary>
    public DateTimeOffset? StatusStartingTime { get; init; }

    /// <summary>Gets the name of the service, or <see langword="null"/>.</summary>
    public string? ServiceName { get; init; }

    /// <summary>Gets the name of the provider of the service, or <see langword="null"/>.</summary>
    public string? ProviderName { get; init; }

    /// <summary>Gets the territory of the list of the service, such as <c>FR</c>, or <see langword="null"/>.</summary>
    public string? Territory { get; init; }

    /// <summary>Gets the qualifiers of the service that apply to the certificate, such as <c>http://uri.etsi.org/TrstSvc/TrustedList/SvcInfoExt/QCForESig</c>.</summary>
    public IReadOnlyList<string> Qualifiers { get; init; } = [];
}
