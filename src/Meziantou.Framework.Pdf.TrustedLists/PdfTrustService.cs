using System.Security.Cryptography.X509Certificates;
using Meziantou.Framework.Pdf.Signing;

namespace Meziantou.Framework.Pdf.TrustedLists;

/// <summary>A trust service of a trusted list (ETSI TS 119 612, 5.5): a certificate authority, a time stamp authority..., its certificates and the history of its statuses.</summary>
public sealed class PdfTrustService
{
    /// <summary>The type of a qualified certificate authority.</summary>
    public const string QualifiedCertificateAuthorityType = "http://uri.etsi.org/TrstSvc/Svctype/CA/QC";

    /// <summary>The type of a qualified time stamp authority.</summary>
    public const string QualifiedTimestampAuthorityType = "http://uri.etsi.org/TrstSvc/Svctype/TSA/QTST";

    private const string StatusPrefix = "http://uri.etsi.org/TrstSvc/TrustedList/Svcstatus/";
    private const string QualifierPrefix = "http://uri.etsi.org/TrstSvc/TrustedList/SvcInfoExt/";
    private const string ForElectronicSignatures = "http://uri.etsi.org/TrstSvc/TrustedList/SvcInfoExt/ForeSignatures";

    private readonly TrustServiceState _current;
    private readonly List<TrustServiceState> _history;

    internal PdfTrustService(string? providerName, string? territory, TrustServiceState current, List<TrustServiceState> history)
    {
        ProviderName = providerName;
        Territory = territory;
        _current = current;
        _history = history;
        History = [.. history.Select(state => new PdfTrustServiceHistory(state.ServiceType, state.Status, state.StatusStartingTime, state.ServiceName, state.Certificates))];
        var all = new List<X509Certificate2>(current.Certificates);
        foreach (var state in history)
        {
            all.AddRange(state.Certificates.Where(certificate => !all.Exists(item => item.RawData.AsSpan().SequenceEqual(certificate.RawData))));
        }

        AllCertificates = all;
    }

    /// <summary>Gets the name of the provider of the service, or <see langword="null"/>.</summary>
    public string? ProviderName { get; }

    /// <summary>Gets the territory of the list of the service, or <see langword="null"/>.</summary>
    public string? Territory { get; }

    /// <summary>Gets the name of the service, or <see langword="null"/>.</summary>
    public string? ServiceName => _current.ServiceName;

    /// <summary>Gets the type of the service, such as <see cref="QualifiedCertificateAuthorityType"/>.</summary>
    public string ServiceType => _current.ServiceType;

    /// <summary>Gets the current status of the service, such as <c>http://uri.etsi.org/TrstSvc/TrustedList/Svcstatus/granted</c>.</summary>
    public string Status => _current.Status;

    /// <summary>Gets the time the current status started.</summary>
    public DateTimeOffset? StatusStartingTime => _current.StatusStartingTime;

    /// <summary>Gets the URIs of the additional service information of the service, such as the usages of a certificate authority (<c>ForeSignatures</c>, <c>ForeSeals</c>).</summary>
    public IReadOnlyList<string> AdditionalServiceInformation => _current.AdditionalInformation;

    /// <summary>Gets the certificates that identify the service now (<c>ServiceDigitalIdentity</c>): the certificates of the authority. <see cref="History"/> gives those of its previous statuses.</summary>
    public IReadOnlyList<X509Certificate2> Certificates => _current.Certificates;

    /// <summary>Gets the certificates of the service, now or in its history.</summary>
    internal IReadOnlyList<X509Certificate2> AllCertificates { get; }

    /// <summary>Gets the previous statuses of the service, the most recent first.</summary>
    public IReadOnlyList<PdfTrustServiceHistory> History { get; }

    /// <summary>
    /// Gets the status of the service at a time for a certificate it issued: whether it was granted, the qualifiers of
    /// the service that apply to the certificate, and whether the certificate is a qualified certificate for electronic
    /// signatures; <see langword="null"/> when the service did not exist at that time.
    /// </summary>
    /// <param name="certificate">The certificate the service issued: its policies and key usages select the qualifiers.</param>
    /// <param name="time">The time.</param>
    /// <param name="trustAnchor">The certificate of the service the chain of the certificate is built to: it must identify the service at that time.</param>
    /// <returns>The status, or <see langword="null"/>.</returns>
    public PdfTrustServiceStatus? GetStatus(X509Certificate2 certificate, DateTimeOffset time, X509Certificate2 trustAnchor)
    {
        ArgumentNullException.ThrowIfNull(certificate);
        ArgumentNullException.ThrowIfNull(trustAnchor);

        // The current status applies from its starting time, and each instance of the history until the next one
        TrustServiceState? state = null;
        foreach (var candidate in _history.Prepend(_current))
        {
            if (candidate.StatusStartingTime is not { } start || start <= time)
            {
                if (state is null || (candidate.StatusStartingTime ?? DateTimeOffset.MinValue) > (state.StatusStartingTime ?? DateTimeOffset.MinValue))
                {
                    state = candidate;
                }
            }
        }

        // The anchor identifies the service at that time: a certificate of a previous status does not identify it after
        // the service changed its keys, and the reverse
        if (state is null || !state.Certificates.Exists(item => item.RawData.AsSpan().SequenceEqual(trustAnchor.RawData)))
            return null;

        // A qualification whose criteria cannot be evaluated withholds the qualification of the certificate
        var qualifiers = new List<string>();
        var isUndetermined = false;
        foreach (var qualification in state.Qualifications)
        {
            switch (TrustedListReader.Matches(qualification.Criteria, certificate))
            {
                case true:
                    qualifiers.AddRange(qualification.Qualifiers.Where(item => !qualifiers.Contains(item, StringComparer.Ordinal)));
                    break;
                case null:
                    isUndetermined = true;
                    break;
            }
        }

        var isGranted = IsGranted(state.Status);
        return new PdfTrustServiceStatus
        {
            TrustAnchors = [trustAnchor],
            IsGranted = isGranted,
            IsQualified = isGranted && !isUndetermined && IsQualified(state, qualifiers),
            ServiceType = state.ServiceType,
            Status = state.Status,
            StatusStartingTime = state.StatusStartingTime,
            ServiceName = state.ServiceName,
            ProviderName = ProviderName,
            Territory = Territory,
            Qualifiers = qualifiers,
        };
    }

    /// <summary>The statuses of a service that is trusted: granted, and the statuses of before Regulation (EU) No 910/2014.</summary>
    private static bool IsGranted(string status) => status.StartsWith(StatusPrefix, StringComparison.Ordinal) && status[StatusPrefix.Length..] is "granted" or "recognisedatnationallevel" or "undersupervision" or "supervisionincessation" or "accredited" or "setbynationallaw";

    /// <summary>
    /// Whether a certificate of a service is qualified for electronic signatures: a qualified certificate authority, for
    /// electronic signatures (the <c>QCForESig</c> qualifier, or the <c>ForeSignatures</c> usage, or no usage), and not
    /// marked <c>NotQualified</c>; or a qualified time stamp authority.
    /// </summary>
    private static bool IsQualified(TrustServiceState state, List<string> qualifiers)
    {
        if (state.ServiceType == QualifiedTimestampAuthorityType)
            return true;

        if (state.ServiceType != QualifiedCertificateAuthorityType || qualifiers.Contains(QualifierPrefix + "NotQualified", StringComparer.Ordinal))
            return false;

        if (qualifiers.Contains(QualifierPrefix + "QCForESig", StringComparer.Ordinal))
            return true;

        if (qualifiers.Contains(QualifierPrefix + "QCForESeal", StringComparer.Ordinal) || qualifiers.Contains(QualifierPrefix + "QCForWSA", StringComparer.Ordinal))
            return false;

        return state.AdditionalInformation.Count == 0 || state.AdditionalInformation.Contains(ForElectronicSignatures, StringComparer.Ordinal);
    }
}
