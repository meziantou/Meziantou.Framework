using System.Runtime.InteropServices;
using System.Security.Cryptography.X509Certificates;
using Meziantou.Framework.Pdf.Signing;

namespace Meziantou.Framework.Pdf.TrustedLists;

/// <summary>
/// Finds the trust services that issued a certificate, with an index of the services by the name of their certificates: a
/// lookup only reads the services that have the name of an issuer of the certificate.
/// </summary>
internal sealed class TrustServiceIndex
{
    private const int MaxChainLength = 8;
    private readonly Dictionary<byte[], List<ServiceIdentity>> _identities = new(NameComparer.Instance);

    public TrustServiceIndex(IEnumerable<PdfTrustService> services)
    {
        foreach (var service in services)
        {
            foreach (var certificate in service.AllCertificates)
            {
                ref var identities = ref CollectionsMarshal.GetValueRefOrAddDefault(_identities, certificate.SubjectName.RawData, out _);
                identities ??= [];
                identities.Add(new ServiceIdentity(service, certificate));
            }
        }
    }

    /// <summary>
    /// The status of the service that issued a certificate. The services that match are those whose certificate is the
    /// certificate, or issued it, or issued one of the certificates of its chain, and whose type fits the certificate:
    /// the certificate authorities for a signer, the time stamp authorities for a time stamp authority.
    /// </summary>
    /// <remarks>
    /// Several services can match, in any order: a list has the same key for services of several types (ETSI TS 119 612,
    /// 5.5.3), and lists an authority and its issuer. The certificate is qualified when all the services that can qualify
    /// it do (ETSI TS 119 615, 4.4.4 and 4.6.4: services with different statuses do not confirm the qualification), and
    /// the result is then the closest of them. If not, it is the closest of all the services.
    /// </remarks>
    public PdfTrustServiceStatus? Find(X509Certificate2 certificate, IReadOnlyCollection<X509Certificate2> otherCertificates, DateTimeOffset time)
    {
        var matches = FindMatches(certificate, otherCertificates);
        if (matches.Count == 0)
            return null;

        var isTimestampAuthority = CertificateHelpers.IsTimestampAuthority(certificate);
        var candidates = Evaluate(matches, certificate, time, isTimestampAuthority);
        var fitting = candidates.FindAll(candidate => isTimestampAuthority ? TrustServiceTypes.IsTimestampAuthority(candidate.Evaluation.State.ServiceType) : TrustServiceTypes.IsCertificateAuthority(candidate.Evaluation.State.ServiceType));
        if (fitting.Count == 0 && isTimestampAuthority)
        {
            // The certificate authorities issue the certificates of the time stamp authorities too: such an authority is trusted, and is not qualified
            fitting = candidates.FindAll(candidate => TrustServiceTypes.IsCertificateAuthority(candidate.Evaluation.State.ServiceType));
        }

        if (fitting.Count == 0)
            return null;

        // The certificate of a signer must be qualified when it was issued too (ETSI TS 119 615, PRO-4.4.4-34 to 36)
        var isQualified = IsQualified(fitting) && (isTimestampAuthority || IsQualified(Evaluate(matches, certificate, PdfTrustService.GetIssueTime(certificate), isTimestampAuthority)));
        var selected = Select(isQualified ? fitting.FindAll(candidate => candidate.Evaluation.IsQualified) : fitting);
        return selected.Match.Service.CreateStatus(selected.Evaluation, selected.Match.Certificate, isQualified);
    }

    private static bool IsQualified(List<Candidate> candidates)
    {
        var qualifying = candidates.FindAll(candidate => candidate.Evaluation.CanQualify);
        return qualifying.Count > 0 && qualifying.TrueForAll(candidate => candidate.Evaluation.IsQualified);
    }

    private static List<Candidate> Evaluate(List<Match> matches, X509Certificate2 certificate, DateTimeOffset time, bool isTimestampAuthority)
    {
        var result = new List<Candidate>();
        foreach (var match in matches)
        {
            // A service has several certificates for the same key: the first one that identifies it at the time is its anchor
            if (!result.Exists(item => ReferenceEquals(item.Match.Service, match.Service)) && match.Service.Evaluate(certificate, time, match.Certificate, isTimestampAuthority) is { } evaluation)
            {
                result.Add(new Candidate(match, evaluation));
            }
        }

        return result;
    }

    /// <summary>The closest service. When several services are as close, the result does not depend on their order.</summary>
    private static Candidate Select(List<Candidate> candidates)
    {
        var depth = candidates.Min(candidate => candidate.Match.Depth);
        return candidates
            .Where(candidate => candidate.Match.Depth == depth)
            // Services of the same type with different statuses are an inconsistency of the lists: the certificate is not trusted
            .GroupBy(candidate => candidate.Evaluation.State.ServiceType, StringComparer.Ordinal)
            .Select(group => group
                .OrderBy(candidate => candidate.Evaluation.IsGranted)
                .ThenBy(candidate => candidate.Match.Service.Territory, StringComparer.Ordinal)
                .ThenBy(candidate => candidate.Match.Service.ProviderName, StringComparer.Ordinal)
                .ThenBy(candidate => candidate.Evaluation.State.ServiceName, StringComparer.Ordinal)
                .ThenBy(candidate => candidate.Evaluation.State.StatusStartingTime)
                .ThenBy(candidate => candidate.Evaluation.State.Status, StringComparer.Ordinal)
                .First())
            // The status of a service of another type does not apply to this one
            .OrderByDescending(candidate => candidate.Evaluation.IsGranted)
            .ThenByDescending(candidate => candidate.Evaluation.CanQualify)
            .ThenBy(candidate => candidate.Evaluation.State.ServiceType, StringComparer.Ordinal)
            .First();
    }

    private List<Match> FindMatches(X509Certificate2 certificate, IReadOnlyCollection<X509Certificate2> otherCertificates)
    {
        var result = new List<Match>();
        var current = certificate;
        for (var depth = 0; depth < MaxChainLength; depth++)
        {
            var subject = current.SubjectName.RawData;
            var issuer = current.IssuerName.RawData;
            foreach (var (service, identity) in _identities.GetValueOrDefault(subject) ?? [])
            {
                if (identity.RawDataMemory.Span.SequenceEqual(current.RawDataMemory.Span))
                {
                    result.Add(new Match(service, identity, depth));
                }
            }

            foreach (var (service, identity) in _identities.GetValueOrDefault(issuer) ?? [])
            {
                if (X509Signature.IsSignedBy(current, identity))
                {
                    result.Add(new Match(service, identity, depth));
                }
            }

            // The issuer of the certificate, among the other certificates
            if (subject.AsSpan().SequenceEqual(issuer))
                break;

            var next = otherCertificates.FirstOrDefault(item => !item.RawDataMemory.Span.SequenceEqual(current.RawDataMemory.Span) && X509Signature.IsIssuedBy(current, item));
            if (next is null)
                break;

            current = next;
        }

        return result;
    }

    private readonly record struct ServiceIdentity(PdfTrustService Service, X509Certificate2 Certificate);

    /// <summary>A service whose certificate is a certificate of the chain, or issued it.</summary>
    private readonly record struct Match(PdfTrustService Service, X509Certificate2 Certificate, int Depth);

    private readonly record struct Candidate(Match Match, TrustServiceEvaluation Evaluation);

    private sealed class NameComparer : IEqualityComparer<byte[]>
    {
        public static NameComparer Instance { get; } = new();

        public bool Equals(byte[]? x, byte[]? y) => x.AsSpan().SequenceEqual(y);

        public int GetHashCode(byte[] obj)
        {
            var hash = new HashCode();
            hash.AddBytes(obj);
            return hash.ToHashCode();
        }
    }
}
