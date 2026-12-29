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
    private const string ForElectronicSignatures = QualifierPrefix + "ForeSignatures";

    // The time the trust services of Regulation (EU) No 910/2014 apply from: July 1, 2016 in Brussels
    private static readonly DateTimeOffset RegulationStart = new(2016, 6, 30, 22, 0, 0, TimeSpan.Zero);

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
        if (history.Count > 0)
        {
            var digests = new HashSet<string>(all.Select(TrustedListSignature.GetDigest), StringComparer.Ordinal);
            foreach (var state in history)
            {
                all.AddRange(state.Certificates.Where(certificate => digests.Add(TrustedListSignature.GetDigest(certificate))));
            }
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

    /// <summary>Gets the previous statuses of the service, in the order of the list: the most recent first.</summary>
    public IReadOnlyList<PdfTrustServiceHistory> History { get; }

    /// <summary>
    /// Gets the status of the service at a time for a certificate it issued: whether it was granted, the qualifiers of
    /// the service that apply to the certificate, and whether the certificate is qualified; <see langword="null"/> when
    /// the service did not exist at that time.
    /// </summary>
    /// <param name="certificate">The certificate the service issued: its policies and key usages select the qualifiers.</param>
    /// <param name="time">The time.</param>
    /// <param name="trustAnchor">The certificate of the service the chain of the certificate is built to: it must identify the service at that time, with its name and its key, or with its key identifier.</param>
    /// <returns>The status, or <see langword="null"/>.</returns>
    /// <remarks>
    /// The certificate of a signer is qualified when the service was a granted qualified certificate authority both at the
    /// time and when the certificate was issued (ETSI TS 119 615, 4.4.4). The certificate of a time stamp authority (it has
    /// the <c>id-kp-timeStamping</c> extended key usage) is qualified when the service is a granted qualified time stamp
    /// authority at the time.
    /// </remarks>
    public PdfTrustServiceStatus? GetStatus(X509Certificate2 certificate, DateTimeOffset time, X509Certificate2 trustAnchor)
    {
        ArgumentNullException.ThrowIfNull(certificate);
        ArgumentNullException.ThrowIfNull(trustAnchor);

        var isTimestampAuthority = CertificateHelpers.IsTimestampAuthority(certificate);
        if (Evaluate(certificate, time, trustAnchor, isTimestampAuthority) is not { } evaluation)
            return null;

        var isQualified = evaluation.IsQualified && (isTimestampAuthority || Evaluate(certificate, GetIssueTime(certificate), trustAnchor, isTimestampAuthority) is { IsQualified: true });
        return CreateStatus(evaluation, trustAnchor, isQualified);
    }

    /// <summary>The time a certificate was issued.</summary>
    internal static DateTimeOffset GetIssueTime(X509Certificate2 certificate) => new(certificate.NotBefore.ToUniversalTime());

    internal PdfTrustServiceStatus CreateStatus(TrustServiceEvaluation evaluation, X509Certificate2 trustAnchor, bool isQualified) => new()
    {
        TrustAnchors = [trustAnchor],
        IsGranted = evaluation.IsGranted,
        IsQualified = isQualified,
        ServiceType = evaluation.State.ServiceType,
        Status = evaluation.State.Status,
        StatusStartingTime = evaluation.State.StatusStartingTime,
        ServiceName = evaluation.State.ServiceName,
        ProviderName = ProviderName,
        Territory = Territory,
        Qualifiers = evaluation.Qualifiers,
    };

    /// <summary>What the service says of a certificate at a time, or <see langword="null"/> when the service did not exist then or when the anchor did not identify it.</summary>
    internal TrustServiceEvaluation? Evaluate(X509Certificate2 certificate, DateTimeOffset time, X509Certificate2 trustAnchor, bool isTimestampAuthority)
    {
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
        if (state is null || !state.IsIdentifiedBy(trustAnchor))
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
        var canQualify = CanQualify(state, qualifiers, time, isTimestampAuthority);
        return new TrustServiceEvaluation(state, qualifiers, isGranted, canQualify, canQualify && isGranted && !isUndetermined && (isTimestampAuthority || !HasExcludingQualifier(qualifiers)));
    }

    /// <summary>The statuses of a service that is trusted: granted, and the statuses of before Regulation (EU) No 910/2014.</summary>
    private static bool IsGranted(string status) => status.StartsWith(StatusPrefix, StringComparison.Ordinal) && status[StatusPrefix.Length..] is "granted" or "recognisedatnationallevel" or "undersupervision" or "supervisionincessation" or "accredited" or "setbynationallaw";

    /// <summary>
    /// Whether a service of this type can qualify the certificate: a qualified time stamp authority for the certificate of
    /// a time stamp authority; for the certificate of a signer, a qualified certificate authority for electronic
    /// signatures (the <c>QCForESig</c> qualifier, or the <c>ForeSignatures</c> usage, or no additional information).
    /// </summary>
    private static bool CanQualify(TrustServiceState state, List<string> qualifiers, DateTimeOffset time, bool isTimestampAuthority)
    {
        if (isTimestampAuthority)
            return state.ServiceType == QualifiedTimestampAuthorityType;

        if (state.ServiceType != QualifiedCertificateAuthorityType)
            return false;

        // Before the Regulation, the services had no usage to check (ETSI TS 119 615, PRO-4.4.4-33)
        return time < RegulationStart
            || state.AdditionalInformation.Count == 0
            || state.AdditionalInformation.Contains(ForElectronicSignatures, StringComparer.Ordinal)
            || qualifiers.Contains(QualifierPrefix + "QCForESig", StringComparer.Ordinal);
    }

    /// <summary>Whether the qualifiers say that the certificate is not qualified, or is qualified for something else than electronic signatures.</summary>
    private static bool HasExcludingQualifier(List<string> qualifiers)
    {
        if (qualifiers.Contains(QualifierPrefix + "NotQualified", StringComparer.Ordinal))
            return true;

        return !qualifiers.Contains(QualifierPrefix + "QCForESig", StringComparer.Ordinal)
            && (qualifiers.Contains(QualifierPrefix + "QCForESeal", StringComparer.Ordinal) || qualifiers.Contains(QualifierPrefix + "QCForWSA", StringComparer.Ordinal));
    }
}
