using Meziantou.Framework.DnsClient.Protocol;
using Meziantou.Framework.DnsClient.Query;
using Meziantou.Framework.DnsClient.Response;
using Meziantou.Framework.DnsClient.Response.Records;

namespace Meziantou.Framework.DnsClient.Internal;

internal sealed class DnssecValidator
{
    private readonly Func<DnsQueryMessage, CancellationToken, Task<DnsResponseMessage>> _queryAsync;
    private readonly IReadOnlyList<DnssecTrustAnchor> _trustAnchors;
    private readonly TimeProvider _timeProvider;
    private readonly DnssecChainCache _chainCache;

    /// <summary>The zones this validation used, failures included, so that it sees the same zone from its start to its end.</summary>
    private readonly Dictionary<string, DnssecZoneResult> _zones = new(StringComparer.Ordinal);
    private readonly Dictionary<DnsDnskeyRecord, ushort> _keyTags = new(ReferenceEqualityComparer.Instance);
    private readonly Dictionary<Nsec3HashKey, byte[]> _nsec3Hashes = [];
    private readonly ushort _ednsUdpPayloadSize;

    /// <summary>
    /// Caps how many auxiliary queries one validation may issue. A hostile response can carry hundreds of RRSIGs with
    /// unrelated signer names, each of which would otherwise start its own walk to the root.
    /// </summary>
    private int _queryBudget = DefaultQueryBudget;
    private string? _lastQueryFailure;

    private const int DefaultQueryBudget = 48;

    /// <summary>
    /// Caps how many keys are tried for one signature. Key tags have 16 bits, so two keys of a zone can have the same one,
    /// but a zone can also choose many keys with the same tag, to make each signature cost as many checks (CVE-2023-50387).
    /// </summary>
    internal const int MaxKeysPerSignature = 4;

    /// <summary>Caps how many signature checks of one validation may fail. A valid response has almost none.</summary>
    internal const int MaxFailedSignatureChecks = 16;

    /// <summary>Caps how many signatures one validation may check: the ones of the longest chain of trust and answer chain need less.</summary>
    internal const int MaxSignatureChecks = 128;

    private int _signatureChecks;
    private int _failedSignatureChecks;

    /// <summary>The canonical form of the RRsets whose signatures were checked: an RRset can have many signatures.</summary>
    private readonly Dictionary<IReadOnlyList<DnsRecord>, (byte[] RData, int Index)[]> _canonicalRrsets = new(ReferenceEqualityComparer.Instance);

    /// <summary>
    /// Caps how many NSEC3 records of a response are considered. A proof needs three of them at most, and one more for each
    /// wildcard of a CNAME chain (CVE-2023-50868).
    /// </summary>
    internal const int MaxNsec3Records = 16;

    /// <summary>
    /// Caps how many CNAME and DNAME links the answer chain may follow. A DNAME whose target is below its owner rewrites
    /// a name into a longer one at each link, and a chain of thousands of CNAME records fits in one response.
    /// </summary>
    internal const int MaxAnswerChainLength = 16;

    public DnssecValidator(
        Func<DnsQueryMessage, CancellationToken, Task<DnsResponseMessage>> queryAsync,
        IReadOnlyList<DnssecTrustAnchor> trustAnchors,
        TimeProvider timeProvider,
        ushort ednsUdpPayloadSize,
        DnssecChainCache? chainCache = null)
    {
        _queryAsync = queryAsync;
        _trustAnchors = trustAnchors;
        _timeProvider = timeProvider;
        _ednsUdpPayloadSize = ednsUdpPayloadSize;
        _chainCache = chainCache ?? new DnssecChainCache(trustAnchors);
    }

    /// <summary>Gets the number of signatures that were checked.</summary>
    internal int SignatureChecks => _signatureChecks;

    /// <summary>Gets the number of times the signed data of an RRset was built.</summary>
    internal int SignedDataBuilds { get; private set; }

    /// <summary>Gets the number of RRsets that were converted to their canonical form.</summary>
    internal int CanonicalizedRrsets => _canonicalRrsets.Count;

    /// <summary>Gets the number of NSEC3 hashes that were computed.</summary>
    internal int Nsec3HashComputations => _nsec3Hashes.Count;

    private bool IsSignatureCheckLimitReached => _signatureChecks >= MaxSignatureChecks || _failedSignatureChecks >= MaxFailedSignatureChecks;

    /// <summary>Determines whether a signature was not checked because of the limits of the validation: the next ones would not be checked either.</summary>
    private bool IsStoppedByLimit(ValidationOutcome outcome)
    {
        return IsSignatureCheckLimitReached && outcome.Issues.Any(issue => issue.Code is DnssecValidationIssueCode.ValidationLimitExceeded);
    }

    public async Task<DnssecValidationResult> ValidateAsync(DnsResponseMessage response, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(response);

        if (response.Header.IsTruncated)
        {
            return CreateResult(DnssecValidationStatus.Indeterminate, new DnssecValidationIssue(DnssecValidationIssueCode.TruncatedResponse, "The DNS response is truncated."));
        }

        if (response.Questions.Count is 0)
        {
            return CreateResult(DnssecValidationStatus.Indeterminate, new DnssecValidationIssue(DnssecValidationIssueCode.MissingQuestion, "The DNS response does not contain a question."));
        }

        var question = response.Questions[0];
        var isNameError = response.Header.ResponseCode is DnsResponseCode.NameError;
        if (!isNameError && response.Header.ResponseCode is not DnsResponseCode.NoError)
        {
            return CreateResult(DnssecValidationStatus.Indeterminate, new DnssecValidationIssue(DnssecValidationIssueCode.InvalidData, $"DNSSEC validation is not defined for response code {response.Header.ResponseCode}.", question.Name, question.Type));
        }

        var answerRrsets = GroupRrsets(response.Answers).ToArray();
        if (answerRrsets.Length is 0)
        {
            var denial = await ValidateDenialAsync(response, question.Name, question.Type, knownKeys: null, DenialKind.NameOrData, cancellationToken).ConfigureAwait(false);
            return ToResult(denial.Outcome);
        }

        // A signed RRset only answers *this* query if it is reachable from the question name, following any CNAME or
        // DNAME hops, in the class of the question. Without this an attacker could return a genuinely signed RRset from a
        // zone they control and have it reported as Secure.
        var chain = SelectAnswerChain(answerRrsets, question);
        if (chain.IsTooLong)
        {
            return CreateResult(DnssecValidationStatus.Bogus, new DnssecValidationIssue(DnssecValidationIssueCode.InvalidData, $"The CNAME and DNAME chain of the answer is longer than {MaxAnswerChainLength} links.", question.Name, question.Type));
        }

        if (chain.Rrsets.Count is 0)
        {
            return CreateResult(DnssecValidationStatus.Bogus, new DnssecValidationIssue(DnssecValidationIssueCode.InvalidData, "No answer RRset corresponds to the question that was asked.", question.Name, question.Type));
        }

        // Secure covers the whole answer section. Only the RRsets of the chain are validated, so any other RRset (another
        // owner name, another class) would be returned to the caller under a Secure status without being checked. This
        // includes an OPT pseudo-record, which is never signed and only belongs to the additional section (RFC 6891
        // section 6.1.1).
        foreach (var rrset in answerRrsets)
        {
            if (!chain.Rrsets.Contains(rrset, ReferenceEqualityComparer.Instance))
            {
                return CreateResult(DnssecValidationStatus.Bogus, new DnssecValidationIssue(DnssecValidationIssueCode.InvalidData, "The answer section contains an RRset that does not answer the question.", DnssecCanonicalizer.ToDisplayName(rrset.Name), rrset.Type));
            }
        }

        if (isNameError && chain.IsAnswered)
        {
            return CreateResult(DnssecValidationStatus.Bogus, new DnssecValidationIssue(DnssecValidationIssueCode.InvalidData, "The response code is NXDOMAIN, but the answer section answers the question.", question.Name, question.Type));
        }

        var outcomes = new List<ValidationOutcome>(chain.Rrsets.Count + 1);
        foreach (var rrset in chain.Rrsets)
        {
            // RFC 6672 section 5.3.1: the CNAME synthesized from a DNAME is not signed; the DNAME it matches, which comes
            // before it in the chain, covers it. Its TTL is not signed either, and is the one of the DNAME (section 3.1).
            if (chain.SynthesizedCnames.FirstOrDefault(item => ReferenceEquals(item.Cname, rrset)) is { } synthesized)
            {
                LimitTimeToLive(rrset.Records, synthesized.Dname.Records[0].TimeToLive);
                continue;
            }

            var outcome = await ValidateRrsetAsync(rrset.Records, rrset.Signatures, isDenial: false, cancellationToken).ConfigureAwait(false);
            outcomes.Add(outcome);

            // RFC 4035 5.3.4: an RRset synthesized from a wildcard needs a denial proving the queried name has no
            // exact match, otherwise a captured wildcard signature can be replayed for a name with real data. Only the
            // signature that verified tells how the RRset was signed: a response can add RRSIGs that do not verify.
            if (outcome.VerifiedSignature is { } signature && signature.Labels < DnssecCanonicalizer.CountRrsigLabels(rrset.Name))
            {
                outcomes.Add(await ValidateWildcardDenialAsync(response, rrset, signature, cancellationToken).ConfigureAwait(false));
            }
        }

        // A chain that does not end with the RRset of the question type ends with a denial: an NXDOMAIN or a NODATA for
        // the last name of the chain, not for the question name
        if (!chain.IsAnswered)
        {
            var denial = await ValidateDenialAsync(response, chain.Target, question.Type, knownKeys: null, DenialKind.NameOrData, cancellationToken).ConfigureAwait(false);
            outcomes.Add(denial.Outcome);
        }

        return ToResult(CombineAll(outcomes));
    }

    /// <param name="rrset">The records of the RRset.</param>
    /// <param name="signatures">The signatures of the RRset.</param>
    /// <param name="isDenial">Whether the RRset is a part of a denial of existence. The caller then checks that the signer is the zone of the denied name.</param>
    /// <param name="cancellationToken">A cancellation token.</param>
    private async Task<ValidationOutcome> ValidateRrsetAsync(IReadOnlyList<DnsRecord> rrset, IReadOnlyList<DnsRrsigRecord> signatures, bool isDenial, CancellationToken cancellationToken)
    {
        if (rrset.Count is 0)
            return ValidationOutcome.Indeterminate(new DnssecValidationIssue(DnssecValidationIssueCode.MissingRecord, "The RRset is empty."));

        var record = rrset[0];
        if (signatures.Count is 0)
        {
            // An unsigned RRset is only acceptable in a zone that is provably unsigned. Inside a zone whose keys were
            // validated, a missing RRSIG means the signatures were stripped.
            var zone = await GetEnclosingZoneAsync(GetNameInZone(record), cancellationToken).ConfigureAwait(false);
            if (zone.Status is DnssecValidationStatus.Insecure)
                return ValidationOutcome.Insecure(zone.Issues);

            return ValidationOutcome.Bogus(new DnssecValidationIssue(DnssecValidationIssueCode.MissingRrsig, "The RRset does not contain a matching RRSIG.", record.Name, record.RecordType));
        }

        var outcomes = new List<ValidationOutcome>(signatures.Count);
        foreach (var signature in signatures)
        {
            // Check the fields of the signature *before* any network I/O. The signer name is attacker-controlled, so
            // fetching keys for it first would let one response fan out into a walk to the root per bogus signature.
            var fieldIssue = GetSignatureFieldIssue(record, signature);
            if (fieldIssue is not null)
            {
                outcomes.Add(ValidationOutcome.Bogus(fieldIssue));
                continue;
            }

            var keys = await GetValidatedDnsKeysAsync(signature.SignerName, cancellationToken).ConfigureAwait(false);
            if (!isDenial && keys.Status is DnssecValidationStatus.Insecure or DnssecValidationStatus.Indeterminate)
            {
                // The signature cannot be checked, and nothing proves that its signer name is the zone of the RRset: it can be
                // any name above it, even when a trust anchor makes the zone of the RRset a signed one. This zone decides.
                var zone = await GetEnclosingZoneAsync(GetNameInZone(record), cancellationToken).ConfigureAwait(false);
                outcomes.Add(zone.Status is DnssecValidationStatus.Secure
                    ? ValidationOutcome.Bogus(new DnssecValidationIssue(DnssecValidationIssueCode.InvalidData, $"The RRSIG signer name is not the zone of the RRset, {DnssecCanonicalizer.ToDisplayName(zone.ZoneName)}, which is signed.", record.Name, record.RecordType))
                    : ValidationOutcome.From(zone.Status, zone.Issues));
                continue;
            }

            if (keys.Status is not DnssecValidationStatus.Secure)
            {
                outcomes.Add(ValidationOutcome.From(keys.Status, keys.Issues));
                continue;
            }

            // RFC 4035 section 5.3.3: one valid signature is enough
            var outcome = VerifySignature(rrset, signature, keys.Keys, cancellationToken);
            if (outcome.Status is DnssecValidationStatus.Secure)
            {
                LimitTimeToLive(signatures, record.TimeToLive);
                return outcome;
            }

            outcomes.Add(outcome);
            if (IsStoppedByLimit(outcome))
                break;
        }

        return CombineAny(outcomes);
    }

    /// <summary>
    /// Returns a name whose enclosing zone is the one that contains the record. At a zone cut, the DS record and the NSEC
    /// record of the delegation are in the parent zone (RFC 4035 section 2.4), and so is the NSEC3 record of any name.
    /// </summary>
    private static string GetNameInZone(DnsRecord record)
    {
        return record switch
        {
            DnsNsecRecord nsec when IsDelegation(nsec.TypeBitMaps) => DnssecCanonicalizer.GetParentName(record.Name),
            DnsNsec3Record => DnssecCanonicalizer.GetParentName(record.Name),
            _ => GetNameInZone(record.Name, record.RecordType),
        };
    }

    /// <summary>Returns a name whose enclosing zone is the one that answers a question: the DS record of a zone is in its parent zone.</summary>
    private static string GetNameInZone(string questionName, DnsQueryType questionType)
    {
        return questionType is DnsQueryType.DS ? DnssecCanonicalizer.GetParentName(questionName) : questionName;
    }

    /// <summary>Returns the validated keys of the zone whose apex is <paramref name="zoneName"/>, the signer name of an RRSIG.</summary>
    private async Task<DnssecZoneResult> GetValidatedDnsKeysAsync(string zoneName, CancellationToken cancellationToken)
    {
        var normalizedZoneName = DnssecCanonicalizer.NormalizeName(zoneName);
        var zone = await GetEnclosingZoneAsync(normalizedZoneName, cancellationToken).ConfigureAwait(false);

        // RFC 4035 5.3.1: the signer name is the apex of the zone that contains the RRset. A signed parent proved there is
        // no zone cut at this name, so there are no keys for it, whatever the response carries.
        if (zone.Status is DnssecValidationStatus.Secure && zone.ZoneName != normalizedZoneName)
        {
            return DnssecZoneResult.Bogus(new DnssecValidationIssue(DnssecValidationIssueCode.InvalidData, "The RRSIG signer name is not a zone apex: the signed parent zone proves there is no delegation at this name.", DnssecCanonicalizer.ToDisplayName(normalizedZoneName), DnsQueryType.DNSKEY));
        }

        return zone;
    }

    /// <summary>
    /// Follows the chain of trust from the root down to <paramref name="name"/> and returns the zone that contains it.
    /// </summary>
    /// <remarks>
    /// The result is Secure with the validated keys of the closest enclosing signed zone, Insecure when a signed parent
    /// proves an unsigned delegation at or above the name, or Bogus/Indeterminate when the chain cannot be validated.
    /// A name is a zone apex only when the result is Secure and <see cref="DnssecZoneResult.ZoneName"/> is the name.
    /// </remarks>
    private async Task<DnssecZoneResult> GetEnclosingZoneAsync(string name, CancellationToken cancellationToken)
    {
        var normalizedName = DnssecCanonicalizer.NormalizeName(name);
        if (_zones.TryGetValue(normalizedName, out var knownZone))
            return knownZone;

        var result = await GetSharedZoneAsync(normalizedName, cancellationToken).ConfigureAwait(false);
        _zones[normalizedName] = result;
        return result;
    }

    /// <summary>Gets the zone from the cache of the client or from a validation in progress, or validates it.</summary>
    /// <remarks>
    /// The first validation that needs a name does the work, with its own limits and its own cancellation token, and gives
    /// the result to the other ones. It always waits for a name above the one it validates, so there is no deadlock.
    /// </remarks>
    private async Task<DnssecZoneResult> GetSharedZoneAsync(string name, CancellationToken cancellationToken)
    {
        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var cachedResult = _chainCache.GetOrStart(name, _timeProvider.GetUtcNow(), out var pending);
            if (cachedResult is not null)
                return cachedResult;

            if (pending is null)
            {
                DnssecZoneResult? result = null;
                try
                {
                    result = await ValidateZoneAsync(name, cancellationToken).ConfigureAwait(false);
                    return result;
                }
                finally
                {
                    _chainCache.Complete(name, result, _timeProvider.GetUtcNow());
                }
            }

            // A null result means that the validation in progress was canceled, which must not fail this one
            var sharedResult = await pending.WaitAsync(cancellationToken).ConfigureAwait(false);
            if (sharedResult is null)
                continue;

            // The other validation reached one of its limits, maybe because of its own response
            if (sharedResult.Issues.Any(issue => issue.Code is DnssecValidationIssueCode.QueryBudgetExceeded or DnssecValidationIssueCode.ValidationLimitExceeded))
                return await ValidateZoneAsync(name, cancellationToken).ConfigureAwait(false);

            return sharedResult;
        }
    }

    private Task<DnssecZoneResult> ValidateZoneAsync(string name, CancellationToken cancellationToken)
    {
        // The closest trust anchor applies (RFC 6840 appendix C.1): the zones above it are not needed
        var trustAnchors = _trustAnchors.Where(anchor => DnssecCanonicalizer.NormalizeName(anchor.Name) == name).ToArray();
        if (trustAnchors.Length > 0)
            return ValidateTrustAnchorAsync(name, trustAnchors, cancellationToken);

        // RFC 4033 section 5: without a trust anchor at or above the name, nothing tells whether it must be signed
        if (name.Length is 0)
            return Task.FromResult(DnssecZoneResult.Indeterminate(new DnssecValidationIssue(DnssecValidationIssueCode.MissingDs, "No trust anchor is configured for the name or for a zone above it.", ".", DnsQueryType.DNSKEY)));

        return ValidateZoneCutAsync(name, cancellationToken);
    }

    /// <summary>Validates the keys of a zone with the trust anchors of the zone.</summary>
    private async Task<DnssecZoneResult> ValidateTrustAnchorAsync(string zoneName, IReadOnlyList<DnssecTrustAnchor> trustAnchors, CancellationToken cancellationToken)
    {
        var displayName = DnssecCanonicalizer.ToDisplayName(zoneName);
        var response = await TryQueryAsync(zoneName, DnsQueryType.DNSKEY, cancellationToken).ConfigureAwait(false);
        if (response is null)
            return DnssecZoneResult.Indeterminate(CreateQueryFailureIssue(zoneName, DnsQueryType.DNSKEY));

        var keys = GetRecords<DnsDnskeyRecord>(response.Answers, zoneName).ToArray();
        if (keys.Length is 0)
            return DnssecZoneResult.Indeterminate(new DnssecValidationIssue(DnssecValidationIssueCode.MissingDnskey, $"The DNSKEY RRset of {displayName} is missing.", displayName, DnsQueryType.DNSKEY));

        var trustedKeys = keys
            .Where(key => trustAnchors.Any(anchor => IsTrustAnchorMatch(anchor, zoneName, key)))
            .ToArray();
        if (trustedKeys.Length is 0)
            return DnssecZoneResult.Bogus(new DnssecValidationIssue(DnssecValidationIssueCode.MissingDs, $"No configured trust anchor matches the DNSKEY RRset of {displayName}.", displayName, DnsQueryType.DNSKEY));

        var signatures = GetSignatures(response.Answers, zoneName, DnsQueryType.DNSKEY).ToArray();
        var validation = VerifyRrsetWithKeys(keys, signatures, trustedKeys, cancellationToken);
        return validation.Status is DnssecValidationStatus.Secure
            ? DnssecZoneResult.Secure(zoneName, keys, GetExpiration(keys[0].TimeToLive))
            : DnssecZoneResult.From(validation.Status, validation.Issues);
    }

    /// <summary>Determines whether there is a zone cut at <paramref name="zoneName"/>, below a zone whose keys are validated.</summary>
    private async Task<DnssecZoneResult> ValidateZoneCutAsync(string zoneName, CancellationToken cancellationToken)
    {
        var parentZone = await GetEnclosingZoneAsync(DnssecCanonicalizer.GetParentName(zoneName), cancellationToken).ConfigureAwait(false);
        if (parentZone.Status is not DnssecValidationStatus.Secure)
            return parentZone;

        var dsResponse = await TryQueryAsync(zoneName, DnsQueryType.DS, cancellationToken).ConfigureAwait(false);
        if (dsResponse is null)
            return DnssecZoneResult.Indeterminate(CreateQueryFailureIssue(zoneName, DnsQueryType.DS));

        var dsRecords = GetRecords<DnsDsRecord>(dsResponse.Answers, zoneName).ToArray();
        if (dsRecords.Length is 0)
        {
            var denial = await ValidateDenialAsync(dsResponse, zoneName, DnsQueryType.DS, parentZone.Keys, DenialKind.Delegation, cancellationToken).ConfigureAwait(false);
            var denialExpiration = Min(parentZone.ExpiresAt, GetExpiration(denial.Records.TimeToLive));
            if (denial.Outcome.Status is not DnssecValidationStatus.Secure)
                return DnssecZoneResult.From(denial.Outcome.Status, denial.Outcome.Issues, denialExpiration);

            // Every name of a signed zone has no DS: only the proof of a delegation without DS makes the child unsigned
            if (ProvesInsecureDelegation(zoneName, dsResponse.Header.ResponseCode is DnsResponseCode.NameError, denial.Records.NsecRecords, denial.Records.Nsec3Records))
                return DnssecZoneResult.Insecure(new DnssecValidationIssue(DnssecValidationIssueCode.MissingDs, "The delegation is authenticated as unsigned.", DnssecCanonicalizer.ToDisplayName(zoneName), DnsQueryType.DS), denialExpiration);

            // The signed parent proves there is no zone cut here: the name belongs to the parent zone
            return parentZone.WithExpiration(denialExpiration);
        }

        var dsSignatures = GetSignatures(dsResponse.Answers, zoneName, DnsQueryType.DS).ToArray();
        var dsValidation = VerifyRrsetWithKeys(dsRecords, dsSignatures, parentZone.Keys, cancellationToken);
        if (dsValidation.Status is not DnssecValidationStatus.Secure)
            return DnssecZoneResult.From(dsValidation.Status, dsValidation.Issues);

        var expiration = Min(parentZone.ExpiresAt, GetExpiration(dsRecords[0].TimeToLive));
        var usableDsRecords = GetUsableDsRecords(dsRecords);
        if (usableDsRecords.Length is 0)
        {
            var issue = dsRecords.Any(ds => DnssecCrypto.IsSupportedAlgorithm(ds.Algorithm))
                ? new DnssecValidationIssue(DnssecValidationIssueCode.UnsupportedDigest, "No DS record of the zone has a supported digest type: the zone is treated as unsigned.", zoneName, DnsQueryType.DS)
                : new DnssecValidationIssue(DnssecValidationIssueCode.UnsupportedAlgorithm, "No DS record of the zone has a supported algorithm: the zone is treated as unsigned.", zoneName, DnsQueryType.DS);
            return DnssecZoneResult.Insecure(issue, expiration);
        }

        var dnskeyResponse = await TryQueryAsync(zoneName, DnsQueryType.DNSKEY, cancellationToken).ConfigureAwait(false);
        if (dnskeyResponse is null)
            return DnssecZoneResult.Indeterminate(CreateQueryFailureIssue(zoneName, DnsQueryType.DNSKEY));

        var keys = GetRecords<DnsDnskeyRecord>(dnskeyResponse.Answers, zoneName).ToArray();
        if (keys.Length is 0)
            return DnssecZoneResult.Indeterminate(new DnssecValidationIssue(DnssecValidationIssueCode.MissingDnskey, "The DNSKEY RRset is missing.", zoneName, DnsQueryType.DNSKEY));

        var matchingKeys = keys.Where(key => IsDsMatch(zoneName, key, usableDsRecords)).ToArray();
        if (matchingKeys.Length is 0)
            return DnssecZoneResult.Bogus(new DnssecValidationIssue(DnssecValidationIssueCode.DigestMismatch, "No DNSKEY matches the DS RRset.", zoneName, DnsQueryType.DNSKEY));

        var dnskeySignatures = GetSignatures(dnskeyResponse.Answers, zoneName, DnsQueryType.DNSKEY).ToArray();
        var dnskeyValidation = VerifyRrsetWithKeys(keys, dnskeySignatures, matchingKeys, cancellationToken);
        return dnskeyValidation.Status is DnssecValidationStatus.Secure
            ? DnssecZoneResult.Secure(zoneName, keys, Min(expiration, GetExpiration(keys[0].TimeToLive)))
            : DnssecZoneResult.From(dnskeyValidation.Status, dnskeyValidation.Issues);
    }

    private DateTimeOffset GetExpiration(uint timeToLive) => _timeProvider.GetUtcNow().AddSeconds(timeToLive);

    private static DateTimeOffset Min(DateTimeOffset left, DateTimeOffset right) => left < right ? left : right;

    /// <summary>Validates a negative answer that carries no NSEC or NSEC3 record: only a provably unsigned zone may omit them.</summary>
    private async Task<ValidationOutcome> ValidateMissingDenialAsync(string questionName, DnsQueryType questionType, IReadOnlyList<DnsDnskeyRecord>? knownKeys, CancellationToken cancellationToken)
    {
        var issue = new DnssecValidationIssue(DnssecValidationIssueCode.InvalidDenialProof, "No NSEC or NSEC3 denial records were present.", questionName, questionType);

        // The caller already validated the keys of the zone, so it is signed and must prove the denial
        if (knownKeys is not null)
            return ValidationOutcome.Bogus(issue);

        var zone = await GetEnclosingZoneAsync(GetNameInZone(questionName, questionType), cancellationToken).ConfigureAwait(false);
        return zone.Status switch
        {
            DnssecValidationStatus.Insecure => ValidationOutcome.Insecure(zone.Issues),
            DnssecValidationStatus.Secure => ValidationOutcome.Bogus(issue),
            _ => ValidationOutcome.From(zone.Status, [.. zone.Issues, issue]),
        };
    }

    /// <summary>
    /// Validates a denial of existence (NXDOMAIN or NODATA) per RFC 4035 section 5.4 and RFC 5155 section 8.
    /// </summary>
    /// <param name="denialKind">
    /// Whether this proves a name/type does not exist, or only that a secure delegation does not exist. NSEC3 opt-out
    /// records prove the latter, but for the former, the best outcome they give is Insecure.
    /// </param>
    private async Task<DenialProof> ValidateDenialAsync(
        DnsResponseMessage response,
        string questionName,
        DnsQueryType questionType,
        IReadOnlyList<DnsDnskeyRecord>? knownKeys,
        DenialKind denialKind,
        CancellationToken cancellationToken)
    {
        var nsecRrsets = GetDenialRrsets(response);
        if (nsecRrsets.Length is 0)
        {
            // An unsigned zone legitimately has no denial records; prove the delegation is unsigned before giving up.
            return new(await ValidateMissingDenialAsync(questionName, questionType, knownKeys, cancellationToken).ConfigureAwait(false));
        }

        if (GetNsec3LimitIssue(nsecRrsets, questionName, questionType) is { } limitIssue)
            return new(ValidationOutcome.Indeterminate(limitIssue));

        var outcomes = new List<ValidationOutcome>(nsecRrsets.Length);
        var recordsByZone = new Dictionary<string, DenialRecords>(StringComparer.Ordinal);

        foreach (var rrset in nsecRrsets)
        {
            // A denial proof only speaks for the zone that signed it. Without this check a signed NSEC/NSEC3 taken
            // from any zone the attacker controls could be replayed to deny the existence of any other name.
            if (!SignsForQuestion(rrset.Signatures, questionName))
                continue;

            var validation = knownKeys is null
                ? await ValidateRrsetAsync(rrset.Records, rrset.Signatures, isDenial: true, cancellationToken).ConfigureAwait(false)
                : VerifyRrsetWithKeys(rrset.Records, rrset.Signatures, knownKeys, cancellationToken);
            if (knownKeys is null && validation.Status is DnssecValidationStatus.Insecure or DnssecValidationStatus.Indeterminate && !IsStoppedByLimit(validation))
            {
                // The signer can be any zone above the name, such as an unsigned one, so the zone of the name decides. When it
                // is signed, the records of the other zones prove nothing: with a CNAME chain, they can be about another name.
                var zone = await GetEnclosingZoneAsync(GetNameInZone(questionName, questionType), cancellationToken).ConfigureAwait(false);
                if (zone.Status is not DnssecValidationStatus.Secure)
                {
                    validation = ValidationOutcome.From(zone.Status, zone.Issues);
                }
                else if (!rrset.Signatures.Any(signature => DnssecCanonicalizer.CompareCanonicalNames(signature.SignerName, zone.ZoneName) is 0))
                {
                    continue;
                }
            }

            outcomes.Add(validation);
            if (validation.Status is not DnssecValidationStatus.Secure)
                continue;

            var signerName = DnssecCanonicalizer.NormalizeName(validation.VerifiedSignature!.SignerName);
            if (!recordsByZone.TryGetValue(signerName, out var zoneRecords))
            {
                zoneRecords = new DenialRecords(signerName);
                recordsByZone.Add(signerName, zoneRecords);
            }

            zoneRecords.Add(rrset.Records);
        }

        if (recordsByZone.Count is 0)
        {
            if (outcomes.Count is 0)
            {
                return new(ValidationOutcome.Bogus(new DnssecValidationIssue(DnssecValidationIssueCode.InvalidDenialProof, "The denial records are not signed by a zone that is authoritative for the queried name.", questionName, questionType)));
            }

            return new(CombineAll(outcomes));
        }

        var combined = CombineAll(outcomes);
        if (combined.Status is not DnssecValidationStatus.Secure)
            return new(combined);

        // The records of one zone must prove the denial by themselves. A zone knows nothing of the names of its child zones,
        // yet its NSEC3 records cover their hashes: with the records of the child zone, they would fill the gaps of a proof.
        // The proof of the zone that contains the name shows by itself that there is no signed zone cut above the name.
        foreach (var records in recordsByZone.Values)
        {
            RemoveNsecRecordsAboveZoneCut(records.NsecRecords, questionName);
        }

        if (recordsByZone.Values.FirstOrDefault(records => IsProven(records, denialKind)) is { } proof)
            return new(ValidationOutcome.Secure(), proof);

        if (denialKind is DenialKind.NameOrData && recordsByZone.Values.FirstOrDefault(records => IsProven(records, DenialKind.NameOrDataWithOptOut)) is { } optOutProof)
            return new(ValidationOutcome.Insecure(CreateOptOutIssue(questionName, questionType)), optOutProof);

        var issue = new DnssecValidationIssue(DnssecValidationIssueCode.InvalidDenialProof, "The denial records are signed but do not prove the requested denial.", questionName, questionType);
        var zonesWithUnsupportedIterations = recordsByZone.Values.Where(records => records.HasUnsupportedIterations).ToArray();
        return new(
            await GetMissingProofOutcomeAsync(zonesWithUnsupportedIterations, questionName, questionType, knownKeys, issue, cancellationToken).ConfigureAwait(false),
            zonesWithUnsupportedIterations.FirstOrDefault() ?? recordsByZone.Values.First());

        bool IsProven(DenialRecords records, DenialKind kind)
        {
            return response.Header.ResponseCode is DnsResponseCode.NameError
                ? ProvesNameError(questionName, records.NsecRecords, records.Nsec3Records, kind)
                : ProvesNoData(questionName, questionType, records.NsecRecords, records.Nsec3Records, kind);
        }
    }

    private static DnssecValidationIssue CreateOptOutIssue(string questionName, DnsQueryType questionType)
    {
        return new DnssecValidationIssue(DnssecValidationIssueCode.Nsec3OptOut, "The NSEC3 record that covers the name has the Opt-Out flag: the zone does not tell whether the name is an unsigned delegation.", questionName, questionType);
    }

    private static DnsRecordRrset[] GetDenialRrsets(DnsResponseMessage response)
    {
        return GroupRrsets(response.Authorities)
            .Where(rrset => rrset.Type is DnsQueryType.NSEC or DnsQueryType.NSEC3)
            .ToArray();
    }

    private static DnssecValidationIssue? GetNsec3LimitIssue(DnsRecordRrset[] denialRrsets, string questionName, DnsQueryType questionType)
    {
        var count = denialRrsets.Where(rrset => rrset.Type is DnsQueryType.NSEC3).Sum(rrset => rrset.Records.Count);
        return count > MaxNsec3Records
            ? new DnssecValidationIssue(DnssecValidationIssueCode.ValidationLimitExceeded, $"The response has {count} NSEC3 records: a proof needs a few of them, and at most {MaxNsec3Records} are accepted.", questionName, questionType)
            : null;
    }

    /// <summary>
    /// Returns the outcome of records that do not prove a denial. It is Bogus, unless the zone of the name asks for more
    /// NSEC3 iterations than the validator accepts: it is then treated as unsigned (RFC 9276 section 3.2). The signatures of
    /// the records were verified, so their zone did publish this number of iterations.
    /// </summary>
    /// <remarks>
    /// The records can come from any zone above the name. The ones of a parent zone say nothing of the names of a signed
    /// child zone: without this check, a response could carry them to make the child zone look unsigned.
    /// </remarks>
    private async Task<ValidationOutcome> GetMissingProofOutcomeAsync(DenialRecords[] zonesWithUnsupportedIterations, string questionName, DnsQueryType questionType, IReadOnlyList<DnsDnskeyRecord>? knownKeys, DnssecValidationIssue issue, CancellationToken cancellationToken)
    {
        if (zonesWithUnsupportedIterations.Length is 0)
            return ValidationOutcome.Bogus(issue);

        // The known keys are the ones of the zone of the name
        if (knownKeys is null)
        {
            var zone = await GetEnclosingZoneAsync(GetNameInZone(questionName, questionType), cancellationToken).ConfigureAwait(false);
            if (zone.Status is DnssecValidationStatus.Insecure)
                return ValidationOutcome.Insecure(zone.Issues);

            if (zone.Status is not DnssecValidationStatus.Secure)
                return ValidationOutcome.From(zone.Status, [.. zone.Issues, issue]);

            if (!Array.Exists(zonesWithUnsupportedIterations, records => records.ZoneName == zone.ZoneName))
                return ValidationOutcome.Bogus(issue);
        }

        return ValidationOutcome.Insecure(new DnssecValidationIssue(DnssecValidationIssueCode.UnsupportedNsec3Iterations, $"The NSEC3 records use more than {DnssecCanonicalizer.MaxNsec3Iterations} iterations: the zone is treated as unsigned.", questionName, questionType));
    }

    /// <summary>
    /// Determines whether a wildcard-expanded answer is accompanied by a proof that the queried name has no exact match
    /// and no closer match than the wildcard that signed it (RFC 4035 section 5.3.4, RFC 5155 section 8.8).
    /// </summary>
    /// <param name="wildcardSignature">The wildcard signature that verified the answer.</param>
    private async Task<ValidationOutcome> ValidateWildcardDenialAsync(DnsResponseMessage response, DnsRecordRrset answer, DnsRrsigRecord wildcardSignature, CancellationToken cancellationToken)
    {
        var questionName = answer.Name;
        var questionType = answer.Type;
        var nsecRrsets = GetDenialRrsets(response);
        if (nsecRrsets.Length is 0)
        {
            return ValidationOutcome.Bogus(new DnssecValidationIssue(DnssecValidationIssueCode.InvalidDenialProof, "The answer was synthesized from a wildcard but the response carries no NSEC or NSEC3 proving the queried name does not exist.", questionName, questionType));
        }

        if (GetNsec3LimitIssue(nsecRrsets, questionName, questionType) is { } limitIssue)
            return ValidationOutcome.Indeterminate(limitIssue);

        var outcomes = new List<ValidationOutcome>(nsecRrsets.Length);
        var records = new DenialRecords(DnssecCanonicalizer.NormalizeName(wildcardSignature.SignerName));

        foreach (var rrset in nsecRrsets)
        {
            // The proof comes from the zone that synthesized the answer, the signer of the wildcard signature. A zone above
            // it knows nothing of the names below its zone cuts, yet the NSEC record of a delegation covers them in
            // canonical order, and the NSEC3 chain of the zone covers their hashes. The RRSIG records of the other zones do
            // not matter: a response can add one, which must not reject a record that the zone signed.
            var signatures = rrset.Signatures.Where(signature => DnssecCanonicalizer.CompareCanonicalNames(signature.SignerName, wildcardSignature.SignerName) is 0).ToArray();
            if (signatures.Length is 0)
                continue;

            var validation = await ValidateRrsetAsync(rrset.Records, signatures, isDenial: true, cancellationToken).ConfigureAwait(false);
            outcomes.Add(validation);
            if (validation.Status is DnssecValidationStatus.Secure)
            {
                records.Add(rrset.Records);
            }
        }

        var combined = outcomes.Count is 0
            ? ValidationOutcome.Bogus(new DnssecValidationIssue(DnssecValidationIssueCode.InvalidDenialProof, "The answer was synthesized from a wildcard but no NSEC or NSEC3 record is signed by the zone of the wildcard.", questionName, questionType))
            : CombineAll(outcomes);
        if (combined.Status is not DnssecValidationStatus.Secure)
            return combined;

        RemoveNsecRecordsAboveZoneCut(records.NsecRecords, questionName);

        // The Labels field of the RRSIG gives the closest encloser of the wildcard that answered. The proof must show that
        // no name exists between it and the queried name: otherwise the signature of a wildcard higher in the tree could
        // be replayed for a name below an existing parent, which the wildcard does not answer.
        var closestEncloser = GetAncestorWithLabels(questionName, wildcardSignature.Labels);
        string message;
        if (!CoversName(questionName, records.NsecRecords, records.Nsec3Records, DenialKind.NameOrDataWithOptOut))
        {
            message = "The answer was synthesized from a wildcard but no NSEC or NSEC3 proves the queried name does not exist.";
        }
        else if (!ProvesWildcardClosestEncloser(questionName, closestEncloser, records.NsecRecords, records.Nsec3Records, DenialKind.NameOrDataWithOptOut))
        {
            message = "The answer was synthesized from a wildcard but the NSEC or NSEC3 records do not prove that the wildcard of the signature is the one that answers the queried name.";
        }
        else if (CoversName(questionName, records.NsecRecords, records.Nsec3Records, DenialKind.NameOrData)
            && ProvesWildcardClosestEncloser(questionName, closestEncloser, records.NsecRecords, records.Nsec3Records, DenialKind.NameOrData))
        {
            return ValidationOutcome.Secure();
        }
        else
        {
            return ValidationOutcome.Insecure(CreateOptOutIssue(questionName, questionType));
        }

        var issue = new DnssecValidationIssue(DnssecValidationIssueCode.InvalidDenialProof, message, questionName, questionType);
        return await GetMissingProofOutcomeAsync(records.HasUnsupportedIterations ? [records] : [], questionName, questionType, knownKeys: null, issue, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Determines whether the denial records prove that <paramref name="closestEncloser"/> is the closest encloser of
    /// <paramref name="name"/>: the NSEC that covers the name shows no deeper existing ancestor (RFC 4035 section 5.3.4),
    /// or an NSEC3 covers the next closer name (RFC 5155 section 8.8).
    /// </summary>
    private bool ProvesWildcardClosestEncloser(string name, string closestEncloser, List<DnsNsecRecord> nsecRecords, List<DnsNsec3Record> nsec3Records, DenialKind denialKind)
    {
        if (nsecRecords.Count > 0)
        {
            var nsecClosestEncloser = GetClosestEncloser(name, nsecRecords, []);
            if (nsecClosestEncloser is not null && DnssecCanonicalizer.CompareCanonicalNames(nsecClosestEncloser, closestEncloser) is 0)
                return true;
        }

        var nextCloser = GetNextCloserName(name, closestEncloser);
        return nsec3Records.Any(nsec3 => IsOptOutUsable(nsec3, denialKind) && Nsec3Covers(nsec3, nextCloser));
    }

    private static string GetAncestorWithLabels(string name, int labels)
    {
        var ancestor = DnssecCanonicalizer.NormalizeName(name);
        while (ancestor.Length > 0 && DnssecCanonicalizer.CountLabels(ancestor) > labels)
        {
            ancestor = DnssecCanonicalizer.GetParentName(ancestor);
        }

        return ancestor;
    }

    /// <summary>Determines whether every signature on a denial RRset was made by a zone at or above the queried name.</summary>
    private static bool SignsForQuestion(IReadOnlyList<DnsRrsigRecord> signatures, string questionName)
    {
        return signatures.Count > 0
            && signatures.All(signature => DnssecCanonicalizer.IsAncestorOrEqual(signature.SignerName, questionName));
    }

    /// <summary>
    /// Removes the NSEC records owned by an ancestor of <paramref name="name"/> that prove nothing about the names below
    /// their owner (RFC 6840 section 4.1). These names follow the owner in canonical order, so the record covers them.
    /// </summary>
    private static void RemoveNsecRecordsAboveZoneCut(List<DnsNsecRecord> nsecRecords, string name)
    {
        nsecRecords.RemoveAll(nsec => !CanDenyNamesBelow(nsec.TypeBitMaps)
            && DnssecCanonicalizer.IsAncestorOrEqual(nsec.Name, name)
            && DnssecCanonicalizer.CompareCanonicalNames(nsec.Name, name) is not 0);
    }

    /// <summary>
    /// Determines whether the NSEC or NSEC3 record of a name can prove that a name below it does not exist (RFC 6840
    /// section 4.1). The record of a delegation (NS without SOA) comes from the parent zone, which knows nothing of the
    /// names of the child zone, and a DNAME redirects the names below its owner.
    /// </summary>
    private static bool CanDenyNamesBelow(IReadOnlyList<DnsQueryType> types)
    {
        return !IsDelegation(types) && !types.Contains(DnsQueryType.DNAME);
    }

    /// <summary>
    /// Determines whether the NSEC or NSEC3 record of a name proves that the name has no record of the type and no CNAME.
    /// The record of a delegation proves it only for DS (RFC 6840 section 4.1): the other records of the name are in the
    /// child zone. The record of a zone apex (SOA) never proves it for DS, which is in the parent zone (RFC 4035 section 2.4):
    /// otherwise, the NSEC record of a signed zone would hide its own DS record. The root has no parent zone.
    /// </summary>
    private static bool ProvesTypeAbsent(string name, IReadOnlyList<DnsQueryType> types, DnsQueryType type)
    {
        var isInThisZone = type is DnsQueryType.DS
            ? !types.Contains(DnsQueryType.SOA) || DnssecCanonicalizer.NormalizeName(name).Length is 0
            : !IsDelegation(types);

        // Any record answers a query for ANY
        if (type is DnsQueryType.ANY && types.Count > 0)
            return false;

        return isInThisZone
            && !types.Contains(type)
            && !types.Contains(DnsQueryType.CNAME);
    }

    /// <summary>Determines whether the NSEC or NSEC3 record is the one of a delegation in the parent zone: NS without SOA.</summary>
    private static bool IsDelegation(IReadOnlyList<DnsQueryType> types)
    {
        return types.Contains(DnsQueryType.NS) && !types.Contains(DnsQueryType.SOA);
    }

    private ValidationOutcome VerifyRrsetWithKeys(IReadOnlyList<DnsRecord> rrset, IReadOnlyList<DnsRrsigRecord> signatures, IReadOnlyList<DnsDnskeyRecord> keys, CancellationToken cancellationToken)
    {
        if (rrset.Count is 0)
            return ValidationOutcome.Indeterminate(new DnssecValidationIssue(DnssecValidationIssueCode.MissingRecord, "The RRset is empty."));

        var record = rrset[0];
        if (signatures.Count is 0)
            return ValidationOutcome.Bogus(new DnssecValidationIssue(DnssecValidationIssueCode.MissingRrsig, "The RRset does not contain a matching RRSIG.", record.Name, record.RecordType));

        var outcomes = new List<ValidationOutcome>(signatures.Count);
        foreach (var signature in signatures)
        {
            var outcome = VerifySignature(rrset, signature, keys, cancellationToken);
            if (outcome.Status is DnssecValidationStatus.Secure)
                return outcome;

            outcomes.Add(outcome);
            if (IsStoppedByLimit(outcome))
                break;
        }

        return CombineAny(outcomes);
    }

    /// <summary>Checks the fields of an RRSIG that do not depend on the keys of its signer (RFC 4035 section 5.3.1).</summary>
    private static DnssecValidationIssue? GetSignatureFieldIssue(DnsRecord record, DnsRrsigRecord signature)
    {
        if (!DnssecCanonicalizer.IsAncestorOrEqual(signature.SignerName, record.Name))
            return new DnssecValidationIssue(DnssecValidationIssueCode.InvalidData, "The RRSIG signer name is not an ancestor of the RRset owner name.", record.Name, record.RecordType);

        // The signed data uses the owner name as is when the Labels field is not lower than its label count, so without
        // this check such an RRSIG would verify as the signature of the owner name.
        if (signature.Labels > DnssecCanonicalizer.CountLabels(record.Name))
            return new DnssecValidationIssue(DnssecValidationIssueCode.InvalidData, "The RRSIG Labels field is greater than the number of labels of the RRset owner name.", record.Name, record.RecordType);

        // RFC 4592 section 4.7: an NSEC record synthesized from a wildcard never proves a negative answer. Otherwise the
        // NSEC record of a wildcard, with its RRSIG, could be published under any name below the parent of the wildcard,
        // to deny the types the wildcard does not have, or to prove an unsigned delegation there.
        if (record.RecordType is DnsQueryType.NSEC or DnsQueryType.NSEC3 && signature.Labels < DnssecCanonicalizer.CountRrsigLabels(record.Name))
            return new DnssecValidationIssue(DnssecValidationIssueCode.InvalidData, "The RRSIG of the NSEC or NSEC3 record is the signature of a wildcard: these records are never synthesized from a wildcard.", record.Name, record.RecordType);

        return null;
    }

    private ValidationOutcome VerifySignature(IReadOnlyList<DnsRecord> rrset, DnsRrsigRecord signature, IReadOnlyList<DnsDnskeyRecord> keys, CancellationToken cancellationToken)
    {
        var record = rrset[0];
        var now = unchecked((uint)_timeProvider.GetUtcNow().ToUnixTimeSeconds());
        var fieldIssue = GetSignatureFieldIssue(record, signature);
        if (fieldIssue is not null)
            return ValidationOutcome.Bogus(fieldIssue);

        // RFC 4034 3.1.5: the 32-bit timestamps use RFC 1982 serial arithmetic, so they must be compared as signed
        // differences rather than as absolute values. A plain comparison breaks when the field wraps in 2106.
        if (IsBefore(now, signature.SignatureInception))
        {
            return ValidationOutcome.Bogus(new DnssecValidationIssue(DnssecValidationIssueCode.SignatureNotYetValid, "The RRSIG inception time is in the future.", record.Name, record.RecordType));
        }

        if (IsBefore(signature.SignatureExpiration, now))
        {
            return ValidationOutcome.Bogus(new DnssecValidationIssue(DnssecValidationIssueCode.SignatureExpired, "The RRSIG has expired.", record.Name, record.RecordType));
        }

        if (!DnssecCrypto.IsSupportedAlgorithm(signature.Algorithm))
        {
            return ValidationOutcome.Indeterminate(new DnssecValidationIssue(DnssecValidationIssueCode.UnsupportedAlgorithm, $"DNSSEC algorithm {signature.Algorithm} is not supported.", record.Name, record.RecordType));
        }

        var candidateKeys = keys
            .Where(key => IsDnskeyUsableForZoneSigning(key) && key.Algorithm == signature.Algorithm && GetKeyTag(key) == signature.KeyTag)
            .ToArray();
        if (candidateKeys.Length is 0)
        {
            return ValidationOutcome.Bogus(new DnssecValidationIssue(DnssecValidationIssueCode.MissingDnskey, "No DNSKEY matches the RRSIG key tag and algorithm.", record.Name, record.RecordType));
        }

        byte[]? signedData = null;
        for (var i = 0; i < candidateKeys.Length; i++)
        {
            if (i >= MaxKeysPerSignature)
                return ValidationOutcome.Indeterminate(new DnssecValidationIssue(DnssecValidationIssueCode.ValidationLimitExceeded, $"More than {MaxKeysPerSignature} DNSKEY records have the key tag and the algorithm of the RRSIG.", record.Name, record.RecordType));

            if (IsSignatureCheckLimitReached)
                return ValidationOutcome.Indeterminate(new DnssecValidationIssue(DnssecValidationIssueCode.ValidationLimitExceeded, $"The validation checked {_signatureChecks} signatures, and {_failedSignatureChecks} of the checks failed: it stops at {MaxSignatureChecks} checks or {MaxFailedSignatureChecks} failures.", record.Name, record.RecordType));

            // The checks do not wait for anything, so nothing else would observe the timeout of the query
            cancellationToken.ThrowIfCancellationRequested();

            _signatureChecks++;
            signedData ??= GetSignedData(rrset, signature);
            var key = candidateKeys[i];
            var verification = DnssecCrypto.VerifySignature(key, signedData, signature.Signature);
            if (verification is DnssecSignatureVerificationStatus.Valid)
            {
                LimitTimeToLive(rrset, signature, now);
                return ValidationOutcome.Secure(signature);
            }

            _failedSignatureChecks++;
            if (verification is DnssecSignatureVerificationStatus.UnsupportedAlgorithm)
            {
                return ValidationOutcome.Indeterminate(new DnssecValidationIssue(DnssecValidationIssueCode.UnsupportedAlgorithm, $"DNSSEC algorithm {key.Algorithm} is not supported.", record.Name, record.RecordType));
            }
        }

        return ValidationOutcome.Bogus(new DnssecValidationIssue(DnssecValidationIssueCode.SignatureVerificationFailed, "No RRSIG signature could be verified with the matching DNSKEY.", record.Name, record.RecordType));
    }

    private byte[] GetSignedData(IReadOnlyList<DnsRecord> rrset, DnsRrsigRecord signature)
    {
        if (!_canonicalRrsets.TryGetValue(rrset, out var canonicalRrset))
        {
            canonicalRrset = DnssecCanonicalizer.GetCanonicalRrset(rrset);
            _canonicalRrsets.Add(rrset, canonicalRrset);
        }

        SignedDataBuilds++;
        return DnssecCanonicalizer.GetSignedData(rrset, canonicalRrset, signature);
    }

    /// <summary>
    /// RFC 4035 section 5.3.3: the signature does not protect the TTL of the records, only the original TTL and the
    /// expiration it carries, so the TTL of a validated RRset and of its RRSIG is lowered to what they allow.
    /// </summary>
    private static void LimitTimeToLive(IReadOnlyList<DnsRecord> rrset, DnsRrsigRecord signature, uint now)
    {
        var timeToLive = Math.Min(signature.TimeToLive, signature.OriginalTtl);
        timeToLive = Math.Min(timeToLive, unchecked(signature.SignatureExpiration - now));
        foreach (var record in rrset)
        {
            timeToLive = Math.Min(timeToLive, record.TimeToLive);
        }

        LimitTimeToLive(rrset, timeToLive);
        signature.TimeToLive = timeToLive;
    }

    private static void LimitTimeToLive(IReadOnlyList<DnsRecord> records, uint maxTimeToLive)
    {
        foreach (var record in records)
        {
            record.TimeToLive = Math.Min(record.TimeToLive, maxTimeToLive);
        }
    }

    private ushort GetKeyTag(DnsDnskeyRecord key)
    {
        if (!_keyTags.TryGetValue(key, out var keyTag))
        {
            keyTag = DnssecCanonicalizer.ComputeKeyTag(key);
            _keyTags.Add(key, keyTag);
        }

        return keyTag;
    }

    /// <summary>Serial-number comparison (RFC 1982): true when <paramref name="left"/> precedes <paramref name="right"/>.</summary>
    private static bool IsBefore(uint left, uint right) => unchecked((int)(left - right)) < 0;

    /// <summary>
    /// Issues an auxiliary query for the chain of trust. Failures are reported as a <see langword="null"/> result so
    /// the caller can produce an Indeterminate verdict: a transient network error while fetching a DS or DNSKEY must
    /// not throw away the answer the caller actually asked for.
    /// </summary>
    private async Task<DnsResponseMessage?> TryQueryAsync(string name, DnsQueryType type, CancellationToken cancellationToken)
    {
        if (_queryBudget <= 0)
            return null;

        _queryBudget--;

        var query = new DnsQueryMessage
        {
            RecursionDesired = true,
            // CheckingDisabled and DnssecOk are required by the algorithm: we validate locally and therefore need the
            // records themselves rather than the upstream resolver's verdict.
            CheckingDisabled = true,
            EdnsOptions = new DnsEdnsOptions
            {
                UdpPayloadSize = _ednsUdpPayloadSize,
                DnssecOk = true,
            },
        };
        query.Questions.Add(new DnsQuestion(DnssecCanonicalizer.ToDisplayName(name), type));

        try
        {
            return await _queryAsync(query, cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            // Cancellation is the caller's decision and must not be downgraded to a verdict.
            throw;
        }
        catch (Exception ex)
        {
            _lastQueryFailure = $"The query for {DnssecCanonicalizer.ToDisplayName(name)} {type} failed: {ex.Message}";
            return null;
        }
    }

    private DnssecValidationIssue CreateQueryFailureIssue(string name, DnsQueryType type)
    {
        var message = _lastQueryFailure ?? $"The query budget was exhausted before {DnssecCanonicalizer.ToDisplayName(name)} {type} could be resolved.";
        var code = _lastQueryFailure is null ? DnssecValidationIssueCode.QueryBudgetExceeded : DnssecValidationIssueCode.ChainQueryFailed;
        _lastQueryFailure = null;
        return new DnssecValidationIssue(code, message, DnssecCanonicalizer.ToDisplayName(name), type);
    }

    /// <summary>Proves that the name exists but carries no record of the queried type (RFC 4035 section 5.4, RFC 5155 section 8.5/8.6).</summary>
    private bool ProvesNoData(string questionName, DnsQueryType questionType, IReadOnlyList<DnsNsecRecord> nsecRecords, IReadOnlyList<DnsNsec3Record> nsec3Records, DenialKind denialKind)
    {
        foreach (var nsec in nsecRecords)
        {
            if (DnssecCanonicalizer.CompareCanonicalNames(nsec.Name, questionName) is 0)
                return ProvesTypeAbsent(questionName, nsec.TypeBitMaps, questionType);
        }

        // RFC 4592 section 2.2.2: an empty non-terminal exists, but has no record, so no NSEC record has its name. The record
        // that covers it proves that it exists when the next name is below it.
        if (nsecRecords.Any(nsec => DnssecCanonicalizer.NsecCovers(nsec.Name, nsec.NextDomainName, questionName) && DnssecCanonicalizer.IsAncestorOrEqual(questionName, nsec.NextDomainName)))
            return true;

        foreach (var nsec3 in nsec3Records)
        {
            if (Nsec3Matches(nsec3, questionName))
                return ProvesTypeAbsent(questionName, nsec3.TypeBitMaps, questionType);
        }

        if (ProvesWildcardNoData(questionName, questionType, nsecRecords, nsec3Records, denialKind))
            return true;

        if (questionType is not DnsQueryType.DS)
            return false;

        // RFC 5155 section 8.6: a NODATA proof for a name covered by an opt-out span is only valid for DS queries.
        return denialKind switch
        {
            DenialKind.Delegation => CoversName(questionName, nsecRecords, nsec3Records, denialKind),
            DenialKind.NameOrDataWithOptOut => CoversName(questionName, nsecRecords, [], denialKind) || IsInOptOutSpan(questionName, nsec3Records),
            _ => CoversName(questionName, nsecRecords, [], denialKind),
        };
    }

    /// <summary>
    /// Proves a NODATA answered by a wildcard: the name does not exist, and the wildcard at its closest encloser, which
    /// would answer it, has no record of the type (RFC 4035 section 3.1.3.4, RFC 5155 section 8.7).
    /// </summary>
    private bool ProvesWildcardNoData(string questionName, DnsQueryType questionType, IReadOnlyList<DnsNsecRecord> nsecRecords, IReadOnlyList<DnsNsec3Record> nsec3Records, DenialKind denialKind)
    {
        var closestEncloser = GetClosestEncloser(questionName, nsecRecords, nsec3Records);
        if (closestEncloser is null)
            return false;

        var wildcard = closestEncloser.Length is 0 ? "*" : "*." + closestEncloser;

        // NSEC: a record covers the name, and the record of the wildcard has neither the type nor CNAME
        if (nsecRecords.Any(nsec => DnssecCanonicalizer.NsecCovers(nsec.Name, nsec.NextDomainName, questionName)))
        {
            foreach (var nsec in nsecRecords)
            {
                if (DnssecCanonicalizer.CompareCanonicalNames(nsec.Name, wildcard) is 0)
                    return ProvesTypeAbsent(wildcard, nsec.TypeBitMaps, questionType);
            }
        }

        // NSEC3: a closest encloser proof (a record matches the closest encloser and another covers the next closer
        // name), and the record of the wildcard has neither the type nor CNAME
        var nextCloser = GetNextCloserName(questionName, closestEncloser);
        if (MatchesClosestEncloser(closestEncloser, nsec3Records) is true && nsec3Records.Any(nsec3 => IsOptOutUsable(nsec3, denialKind) && Nsec3Covers(nsec3, nextCloser)))
        {
            foreach (var nsec3 in nsec3Records)
            {
                if (Nsec3Matches(nsec3, wildcard))
                    return ProvesTypeAbsent(wildcard, nsec3.TypeBitMaps, questionType);
            }
        }

        return false;
    }

    /// <summary>
    /// Proves that the name does not exist. RFC 4035 section 5.4 requires two proofs: one covering the queried name and
    /// one showing that no wildcard at the closest encloser could have synthesized an answer. With NSEC3 (RFC 5155
    /// section 8.4), the proof covers the next closer name of the closest encloser, not only the queried name: a covered
    /// queried name below an existing name the proof omits would let a wildcard of that name answer it.
    /// </summary>
    private bool ProvesNameError(string questionName, IReadOnlyList<DnsNsecRecord> nsecRecords, IReadOnlyList<DnsNsec3Record> nsec3Records, DenialKind denialKind)
    {
        var closestEncloser = GetClosestEncloser(questionName, nsecRecords, nsec3Records);
        if (closestEncloser is null)
            return false;

        var nextCloser = GetNextCloserName(questionName, closestEncloser);
        if (!CoversName(questionName, nsecRecords, [], denialKind) && !CoversName(nextCloser, [], nsec3Records, denialKind))
            return false;

        // The wildcard must be covered: an NSEC or NSEC3 record that matches it shows that it exists, so it answers the name
        var wildcard = closestEncloser.Length is 0 ? "*" : "*." + closestEncloser;
        return CoversName(wildcard, nsecRecords, nsec3Records, denialKind);
    }

    /// <summary>Determines whether some NSEC/NSEC3 proves the name does not exist (its hash or canonical position falls inside a gap).</summary>
    private bool CoversName(string name, IReadOnlyList<DnsNsecRecord> nsecRecords, IReadOnlyList<DnsNsec3Record> nsec3Records, DenialKind denialKind)
    {
        foreach (var nsec in nsecRecords)
        {
            if (DnssecCanonicalizer.NsecCovers(nsec.Name, nsec.NextDomainName, name))
                return true;
        }

        foreach (var nsec3 in nsec3Records)
        {
            if (!IsOptOutUsable(nsec3, denialKind))
                continue;

            if (Nsec3Covers(nsec3, name))
                return true;
        }

        return false;
    }

    /// <summary>
    /// Determines the closest encloser: the deepest ancestor of <paramref name="questionName"/> that provably exists.
    /// </summary>
    /// <remarks>
    /// For NSEC3 (RFC 5155 section 8.3) it is the deepest ancestor whose hash matches an NSEC3 owner. For NSEC it is
    /// derived from the covering record: the owner and next names both exist in the zone, so the longest suffix either
    /// shares with the queried name is an existing ancestor. Deriving it this way rather than demanding an exact owner
    /// match is what makes minimally-covering NSEC zones (RFC 4470) validate.
    /// </remarks>
    private string? GetClosestEncloser(string questionName, IReadOnlyList<DnsNsecRecord> nsecRecords, IReadOnlyList<DnsNsec3Record> nsec3Records)
    {
        string? closest = null;

        foreach (var nsec in nsecRecords)
        {
            if (!DnssecCanonicalizer.NsecCovers(nsec.Name, nsec.NextDomainName, questionName))
                continue;

            closest = Deeper(closest, DnssecCanonicalizer.GetLongestCommonSuffix(questionName, nsec.Name));
            closest = Deeper(closest, DnssecCanonicalizer.GetLongestCommonSuffix(questionName, nsec.NextDomainName));
        }

        var nsec3ClosestEncloser = GetNsec3ClosestEncloser(questionName, nsec3Records);
        if (nsec3ClosestEncloser is not null)
            return Deeper(closest, nsec3ClosestEncloser);

        // The closest encloser must be a proper ancestor: the queried name itself does not exist.
        if (closest is not null && DnssecCanonicalizer.CountLabels(closest) >= DnssecCanonicalizer.CountLabels(questionName))
            return null;

        return closest;
    }

    /// <summary>
    /// RFC 5155 section 8.3: the closest encloser is the deepest proper ancestor whose hash matches an NSEC3 owner. There is
    /// none when the record of that ancestor is a delegation or a DNAME: the zone proves nothing about the names below it.
    /// </summary>
    private string? GetNsec3ClosestEncloser(string name, IReadOnlyList<DnsNsec3Record> nsec3Records)
    {
        if (nsec3Records.Count is 0)
            return null;

        var candidate = DnssecCanonicalizer.GetParentName(DnssecCanonicalizer.NormalizeName(name));
        while (true)
        {
            if (MatchesClosestEncloser(candidate, nsec3Records) is { } canDenyNamesBelow)
                return canDenyNamesBelow ? candidate : null;

            if (candidate.Length is 0)
                return null;

            candidate = DnssecCanonicalizer.GetParentName(candidate);
        }
    }

    /// <summary>
    /// Determines whether the NSEC3 records that match <paramref name="name"/> prove that it is the closest encloser of the
    /// names below it. The record of a delegation or a DNAME proves that the name exists, but nothing about the names below
    /// it (RFC 6840 section 4.1).
    /// </summary>
    /// <returns><see langword="null"/> when no record matches the name.</returns>
    private bool? MatchesClosestEncloser(string name, IReadOnlyList<DnsNsec3Record> nsec3Records)
    {
        bool? result = null;
        foreach (var nsec3 in nsec3Records)
        {
            if (Nsec3Matches(nsec3, name))
            {
                result = (result ?? true) && CanDenyNamesBelow(nsec3.TypeBitMaps);
            }
        }

        return result;
    }

    /// <summary>RFC 5155 section 1.3: the next closer name is the ancestor of the name that has one label more than the closest encloser.</summary>
    private static string GetNextCloserName(string name, string closestEncloser)
    {
        var closestEncloserLabels = DnssecCanonicalizer.CountLabels(closestEncloser);
        var nextCloser = DnssecCanonicalizer.NormalizeName(name);
        while (DnssecCanonicalizer.CountLabels(nextCloser) > closestEncloserLabels + 1)
        {
            nextCloser = DnssecCanonicalizer.GetParentName(nextCloser);
        }

        return nextCloser;
    }

    /// <summary>
    /// Determines whether a validated proof that <paramref name="name"/> has no DS also proves that the name is a zone cut,
    /// i.e. an unsigned delegation (RFC 6840 section 4.4, RFC 5155 section 8.9).
    /// </summary>
    /// <remarks>
    /// Every name of a signed zone that is not a delegation has no DS either, so the proof alone does not make anything
    /// unsigned: the NSEC or NSEC3 of the name must show the NS type of a delegation, and neither the SOA type of a zone
    /// apex (the proof would then come from the child zone) nor DS. Without a record for the name, only an opt-out NSEC3
    /// covering the next closer name of a proven closest encloser leaves room for an unsigned delegation.
    /// </remarks>
    private bool ProvesInsecureDelegation(string name, bool isNameError, IReadOnlyList<DnsNsecRecord> nsecRecords, IReadOnlyList<DnsNsec3Record> nsec3Records)
    {
        // A name that does not exist is not a zone cut
        if (isNameError)
            return false;

        foreach (var nsec in nsecRecords)
        {
            if (DnssecCanonicalizer.CompareCanonicalNames(nsec.Name, name) is 0)
                return IsUnsignedDelegation(nsec.TypeBitMaps);
        }

        foreach (var nsec3 in nsec3Records)
        {
            if (Nsec3Matches(nsec3, name))
                return IsUnsignedDelegation(nsec3.TypeBitMaps);
        }

        return IsInOptOutSpan(name, nsec3Records);

        static bool IsUnsignedDelegation(IReadOnlyList<DnsQueryType> types)
        {
            return IsDelegation(types) && !types.Contains(DnsQueryType.DS);
        }
    }

    /// <summary>
    /// Determines whether a closest encloser proof shows that the name can be an unsigned delegation: the NSEC3 record that
    /// covers the next closer name has the Opt-Out flag (RFC 5155 sections 8.6 and 8.9).
    /// </summary>
    private bool IsInOptOutSpan(string name, IReadOnlyList<DnsNsec3Record> nsec3Records)
    {
        var closestEncloser = GetNsec3ClosestEncloser(name, nsec3Records);
        if (closestEncloser is null)
            return false;

        var nextCloser = GetNextCloserName(name, closestEncloser);
        return nsec3Records.Any(nsec3 => IsOptOut(nsec3) && Nsec3Covers(nsec3, nextCloser));
    }

    private static string? Deeper(string? left, string right)
    {
        if (left is null)
            return right;

        return DnssecCanonicalizer.CountLabels(right) > DnssecCanonicalizer.CountLabels(left) ? right : left;
    }

    private bool Nsec3Matches(DnsNsec3Record record, string name)
    {
        var ownerHash = GetNsec3OwnerHash(record);
        if (ownerHash.Length is 0)
            return false;

        var hash = GetNsec3Hash(name, record);
        return hash.Length > 0 && ownerHash.AsSpan().SequenceEqual(hash);
    }

    private bool Nsec3Covers(DnsNsec3Record record, string name)
    {
        var ownerHash = GetNsec3OwnerHash(record);
        if (ownerHash.Length is 0)
            return false;

        var hash = GetNsec3Hash(name, record);
        return hash.Length > 0 && DnssecCanonicalizer.Nsec3Covers(ownerHash, record.NextHashedOwnerName, hash);
    }

    /// <summary>
    /// Returns the hash of a name with the parameters of an NSEC3 record. The records of a zone have the same parameters, so
    /// each name is hashed once whatever the number of records.
    /// </summary>
    private byte[] GetNsec3Hash(string name, DnsNsec3Record record)
    {
        var key = new Nsec3HashKey(DnssecCanonicalizer.NormalizeName(name), record.HashAlgorithm, record.Iterations, Convert.ToHexString(record.Salt));
        if (!_nsec3Hashes.TryGetValue(key, out var hash))
        {
            hash = DnssecCanonicalizer.ComputeNsec3Hash(name, record);
            _nsec3Hashes.Add(key, hash);
        }

        return hash;
    }

    /// <summary>
    /// RFC 5155 section 6: an NSEC3 with the Opt-Out flag set only proves that no *signed delegation* exists in its
    /// span. An unsigned delegation may exist there, so it does not prove that a name does not exist. The proof is still
    /// valid (section 8.4), but its result is not authenticated (section 9.2): the zones with many unsigned delegations,
    /// such as .com, use this flag in all their records.
    /// </summary>
    private static bool IsOptOutUsable(DnsNsec3Record record, DenialKind denialKind)
    {
        return !IsOptOut(record) || denialKind is not DenialKind.NameOrData;
    }

    private static bool IsOptOut(DnsNsec3Record record)
    {
        const byte OptOutFlag = 0x01;
        return (record.Flags & OptOutFlag) is not 0;
    }

    private static byte[] GetNsec3OwnerHash(DnsNsec3Record record)
    {
        var label = DnsNameComparer.SplitLabels(DnssecCanonicalizer.NormalizeName(record.Name));
        return label.Length is 0 ? [] : DnssecCanonicalizer.DecodeBase32Hex(label[0]);
    }

    /// <summary>
    /// Selects the answer RRsets that actually answer the question, following the CNAME/DNAME chain from the queried
    /// name in the class of the question. The other RRsets of the answer section are not part of the chain.
    /// </summary>
    private static AnswerChain SelectAnswerChain(IReadOnlyList<DnsRecordRrset> rrsets, DnsQuestion question)
    {
        var selected = new List<DnsRecordRrset>();
        var synthesizedCnames = new List<SynthesizedCname>();
        var target = DnssecCanonicalizer.NormalizeName(question.Name);
        var visited = new HashSet<string>(StringComparer.Ordinal);
        var candidates = rrsets.Where(rrset => rrset.RecordClass == question.QueryClass).ToArray();
        var links = 0;

        while (visited.Add(target))
        {
            if (links++ > MaxAnswerChainLength)
                return new(selected, synthesizedCnames, target, IsAnswered: false, IsTooLong: true);

            // RFC 6840 section 4.2: every RRset of the name answers a query for ANY, including a CNAME, which is then not
            // followed. A name below a DNAME has no record: its CNAME is the synthesized one, handled below.
            if (question.Type is DnsQueryType.ANY && GetApplicableDname(candidates, target) is null)
            {
                var matches = candidates.Where(rrset => DnssecCanonicalizer.CompareCanonicalNames(rrset.Name, target) is 0).ToArray();
                if (matches.Length > 0)
                {
                    selected.AddRange(matches);
                    return new(selected, synthesizedCnames, target, IsAnswered: true, IsTooLong: false);
                }

                break;
            }

            var match = candidates.FirstOrDefault(rrset =>
                rrset.Type == question.Type && DnssecCanonicalizer.CompareCanonicalNames(rrset.Name, target) is 0);
            if (match is not null)
            {
                selected.Add(match);
                return new(selected, synthesizedCnames, target, IsAnswered: true, IsTooLong: false);
            }

            var cname = candidates.FirstOrDefault(rrset =>
                rrset.Type is DnsQueryType.CNAME && DnssecCanonicalizer.CompareCanonicalNames(rrset.Name, target) is 0);
            var cnameTarget = cname is { Records: [DnsCnameRecord cnameRecord] } ? DnssecCanonicalizer.NormalizeName(cnameRecord.CanonicalName) : null;

            // RFC 6672: a DNAME redirects the names below its owner (not the owner itself). The CNAME a server synthesizes
            // for the current name is covered by the DNAME when it points to the synthesized name; the chain goes on to
            // that name even when the server did not include the CNAME.
            var dname = GetApplicableDname(candidates, target);
            var synthesizedTarget = dname is null ? null : SynthesizeDnameTarget(target, dname);
            if (dname is not null && !selected.Contains(dname, ReferenceEqualityComparer.Instance))
            {
                selected.Add(dname);
            }

            if (dname is not null && synthesizedTarget is not null && (cname is null || (cnameTarget is not null && DnssecCanonicalizer.CompareCanonicalNames(cnameTarget, synthesizedTarget) is 0)))
            {
                if (cname is not null)
                {
                    selected.Add(cname);
                    synthesizedCnames.Add(new(cname, dname));
                }

                target = synthesizedTarget;
                continue;
            }

            // Any other CNAME is a record of the zone, validated with its own signature
            if (cname is null || cnameTarget is null)
                break;

            selected.Add(cname);
            target = cnameTarget;
        }

        return new(selected, synthesizedCnames, target, IsAnswered: false, IsTooLong: false);
    }

    /// <summary>Returns the DNAME whose owner is the deepest proper ancestor of <paramref name="name"/>, if any.</summary>
    private static DnsRecordRrset? GetApplicableDname(IReadOnlyList<DnsRecordRrset> rrsets, string name)
    {
        DnsRecordRrset? result = null;
        foreach (var rrset in rrsets)
        {
            if (rrset.Type is not DnsQueryType.DNAME || !DnssecCanonicalizer.IsAncestorOrEqual(rrset.Name, name) || DnssecCanonicalizer.CompareCanonicalNames(rrset.Name, name) is 0)
                continue;

            if (result is null || DnssecCanonicalizer.CountLabels(rrset.Name) > DnssecCanonicalizer.CountLabels(result.Name))
            {
                result = rrset;
            }
        }

        return result;
    }

    /// <summary>
    /// RFC 6672 section 2.2: replaces the DNAME owner suffix of <paramref name="name"/> with the DNAME target. Returns
    /// <see langword="null"/> when the result is longer than a name can be (the server answers YXDOMAIN).
    /// </summary>
    private static string? SynthesizeDnameTarget(string name, DnsRecordRrset dname)
    {
        if (dname.Records is not [DnsDnameRecord record])
            return null;

        var labels = DnsNameComparer.SplitLabels(DnssecCanonicalizer.NormalizeName(name));
        var prefixLength = labels.Length - DnssecCanonicalizer.CountLabels(dname.Name);
        if (prefixLength <= 0)
            return null;

        var prefix = string.Join('.', labels, 0, prefixLength);
        var target = DnssecCanonicalizer.NormalizeName(record.Target);
        var result = target.Length is 0 ? prefix : prefix + "." + target;
        return DnssecCanonicalizer.GetWireLength(result) > DnsName.MaxLength ? null : result;
    }

    private static IEnumerable<DnsRecordRrset> GroupRrsets(IReadOnlyList<DnsRecord> records)
    {
        var signatures = records
            .OfType<DnsRrsigRecord>()
            .ToLookup(signature => new RrsetKey(DnssecCanonicalizer.NormalizeName(signature.Name), signature.TypeCovered, signature.RecordClass));

        return records
            .Where(record => record is not DnsRrsigRecord)
            .GroupBy(record => new RrsetKey(DnssecCanonicalizer.NormalizeName(record.Name), record.RecordType, record.RecordClass))
            .Select(group => new DnsRecordRrset(
                group.Key.Name,
                group.Key.Type,
                group.Key.RecordClass,
                group.ToArray(),
                signatures[group.Key].ToArray()));
    }

    private static IEnumerable<T> GetRecords<T>(IReadOnlyList<DnsRecord> records, string name)
        where T : DnsRecord
    {
        var normalizedName = DnssecCanonicalizer.NormalizeName(name);
        return records.OfType<T>().Where(record => DnssecCanonicalizer.NormalizeName(record.Name) == normalizedName);
    }

    private static IEnumerable<DnsRrsigRecord> GetSignatures(IReadOnlyList<DnsRecord> records, string name, DnsQueryType type)
    {
        var normalizedName = DnssecCanonicalizer.NormalizeName(name);
        return records
            .OfType<DnsRrsigRecord>()
            .Where(record => record.TypeCovered == type && DnssecCanonicalizer.NormalizeName(record.Name) == normalizedName);
    }

    private bool IsTrustAnchorMatch(DnssecTrustAnchor anchor, string ownerName, DnsDnskeyRecord key)
    {
        return IsDnskeyUsableForZoneSigning(key)
            && anchor.KeyTag == GetKeyTag(key)
            && anchor.Algorithm == key.Algorithm
            && DnssecCanonicalizer.IsSupportedDigest(anchor.DigestType)
            && DnssecCanonicalizer.ComputeDigest(ownerName, key, anchor.DigestType).AsSpan().SequenceEqual(anchor.Digest.Span);
    }

    /// <summary>
    /// Returns the DS records that can authenticate a key. The ones with an unsupported algorithm or digest type are
    /// disregarded (RFC 6840 section 5.2), and the SHA-1 digests too when there is a stronger one (RFC 4509 section 3), so
    /// that they cannot be used to get around it.
    /// </summary>
    private static DnsDsRecord[] GetUsableDsRecords(DnsDsRecord[] dsRecords)
    {
        const byte Sha1DigestType = 1;

        var supported = dsRecords.Where(ds => DnssecCrypto.IsSupportedAlgorithm(ds.Algorithm) && DnssecCanonicalizer.IsSupportedDigest(ds.DigestType)).ToArray();
        var stronger = supported.Where(ds => ds.DigestType is not Sha1DigestType).ToArray();
        return stronger.Length > 0 ? stronger : supported;
    }

    private bool IsDsMatch(string ownerName, DnsDnskeyRecord key, DnsDsRecord[] dsRecords)
    {
        if (!IsDnskeyUsableForZoneSigning(key))
            return false;

        // The digest of the key is computed once for each type, whatever the number of DS records with its tag
        foreach (var group in dsRecords.Where(ds => ds.KeyTag == GetKeyTag(key) && ds.Algorithm == key.Algorithm).GroupBy(ds => ds.DigestType))
        {
            var digest = DnssecCanonicalizer.ComputeDigest(ownerName, key, group.Key);
            if (group.Any(ds => digest.AsSpan().SequenceEqual(ds.Digest)))
                return true;
        }

        return false;
    }

    private static bool IsDnskeyUsableForZoneSigning(DnsDnskeyRecord key)
    {
        const ushort ZoneKeyFlag = 0x0100;
        const ushort RevokeFlag = 0x0080;

        return key.Protocol is 3
            && (key.Flags & ZoneKeyFlag) is ZoneKeyFlag
            && (key.Flags & RevokeFlag) is 0;
    }

    private static DnssecValidationResult ToResult(ValidationOutcome outcome)
    {
        return new(outcome.Status, outcome.Issues);
    }

    private static DnssecValidationResult CreateResult(DnssecValidationStatus status, DnssecValidationIssue issue)
    {
        return new(status, [issue]);
    }

    private static ValidationOutcome CombineAny(IReadOnlyList<ValidationOutcome> outcomes)
    {
        if (outcomes.Count is 0)
            return ValidationOutcome.Indeterminate(new DnssecValidationIssue(DnssecValidationIssueCode.MissingRecord, "No DNSSEC validation outcomes were produced."));

        if (outcomes.Any(outcome => outcome.Status is DnssecValidationStatus.Secure))
            return ValidationOutcome.Secure();

        var issues = outcomes.SelectMany(outcome => outcome.Issues).ToArray();
        if (outcomes.Any(outcome => outcome.Status is DnssecValidationStatus.Bogus))
            return ValidationOutcome.From(DnssecValidationStatus.Bogus, issues);

        if (outcomes.Any(outcome => outcome.Status is DnssecValidationStatus.Indeterminate))
            return ValidationOutcome.From(DnssecValidationStatus.Indeterminate, issues);

        if (outcomes.Any(outcome => outcome.Status is DnssecValidationStatus.Insecure))
            return ValidationOutcome.From(DnssecValidationStatus.Insecure, issues);

        return ValidationOutcome.From(DnssecValidationStatus.NotValidated, issues);
    }

    private static ValidationOutcome CombineAll(IReadOnlyList<ValidationOutcome> outcomes)
    {
        if (outcomes.Count is 0)
            return ValidationOutcome.Indeterminate(new DnssecValidationIssue(DnssecValidationIssueCode.MissingRecord, "No DNSSEC validation outcomes were produced."));

        var issues = outcomes.SelectMany(outcome => outcome.Issues).ToArray();
        if (outcomes.Any(outcome => outcome.Status is DnssecValidationStatus.Bogus))
            return ValidationOutcome.From(DnssecValidationStatus.Bogus, issues);

        if (outcomes.Any(outcome => outcome.Status is DnssecValidationStatus.Indeterminate))
            return ValidationOutcome.From(DnssecValidationStatus.Indeterminate, issues);

        if (outcomes.Any(outcome => outcome.Status is DnssecValidationStatus.Insecure))
            return ValidationOutcome.From(DnssecValidationStatus.Insecure, issues);

        if (outcomes.All(outcome => outcome.Status is DnssecValidationStatus.Secure))
            return ValidationOutcome.Secure();

        return ValidationOutcome.From(DnssecValidationStatus.NotValidated, issues);
    }

    private readonly record struct RrsetKey(string Name, DnsQueryType Type, DnsQueryClass RecordClass);

    private readonly record struct Nsec3HashKey(string Name, byte Algorithm, ushort Iterations, string Salt);

    private sealed record DnsRecordRrset(string Name, DnsQueryType Type, DnsQueryClass RecordClass, IReadOnlyList<DnsRecord> Records, IReadOnlyList<DnsRrsigRecord> Signatures);

    /// <summary>
    /// The RRsets on the path from the question name to its answer, the CNAMEs among them that are synthesized from a
    /// DNAME, and the last name of that path.
    /// </summary>
    private sealed record AnswerChain(IReadOnlyList<DnsRecordRrset> Rrsets, IReadOnlyList<SynthesizedCname> SynthesizedCnames, string Target, bool IsAnswered, bool IsTooLong);

    /// <summary>A CNAME that a server synthesized from a DNAME.</summary>
    private sealed record SynthesizedCname(DnsRecordRrset Cname, DnsRecordRrset Dname);

    /// <summary>The outcome of a denial of existence, and the validated records it rests on.</summary>
    private sealed record DenialProof(ValidationOutcome Outcome, DenialRecords Records)
    {
        public DenialProof(ValidationOutcome outcome)
            : this(outcome, new DenialRecords(zoneName: ""))
        {
        }
    }

    /// <summary>The NSEC and NSEC3 records of a response that a zone signed, without the NSEC3 records to ignore.</summary>
    private sealed class DenialRecords(string zoneName)
    {
        private uint? _timeToLive;

        /// <summary>Gets the normalized name of the zone that signed the records.</summary>
        public string ZoneName { get; } = zoneName;

        public List<DnsNsecRecord> NsecRecords { get; } = [];

        public List<DnsNsec3Record> Nsec3Records { get; } = [];

        /// <summary>Gets whether NSEC3 records were ignored because they need too many iterations.</summary>
        public bool HasUnsupportedIterations { get; private set; }

        /// <summary>Gets the lowest TTL of the records, the ignored ones included, or 0 when there are none.</summary>
        public uint TimeToLive => _timeToLive ?? 0;

        public void Add(IReadOnlyList<DnsRecord> records)
        {
            foreach (var record in records)
            {
                _timeToLive = Math.Min(_timeToLive ?? uint.MaxValue, record.TimeToLive);
                switch (record)
                {
                    case DnsNsecRecord nsec:
                        NsecRecords.Add(nsec);
                        break;

                    // RFC 5155 sections 8.1 and 8.2: the records with an unknown hash algorithm or with a flag other than
                    // Opt-Out must be ignored
                    case DnsNsec3Record { HashAlgorithm: not 1 } or DnsNsec3Record { Flags: > 1 }:
                        break;

                    // RFC 5155 section 3: the owner name is a hash, as a label below the name of the zone
                    case DnsNsec3Record when DnssecCanonicalizer.GetParentName(record.Name) != ZoneName:
                        break;

                    case DnsNsec3Record { Iterations: > DnssecCanonicalizer.MaxNsec3Iterations }:
                        HasUnsupportedIterations = true;
                        break;

                    // RFC 5155 section 8.2: the records of a zone must have the same parameters. Otherwise, each record
                    // would need its own hash of each name.
                    case DnsNsec3Record nsec3 when !Nsec3Records.Exists(other => !HasSameParameters(other, nsec3)):
                        Nsec3Records.Add(nsec3);
                        break;
                }
            }
        }

        private static bool HasSameParameters(DnsNsec3Record left, DnsNsec3Record right)
        {
            return left.HashAlgorithm == right.HashAlgorithm
                && left.Iterations == right.Iterations
                && left.Salt.AsSpan().SequenceEqual(right.Salt);
        }
    }

    private sealed class ValidationOutcome
    {
        private ValidationOutcome(DnssecValidationStatus status, IReadOnlyList<DnssecValidationIssue> issues, DnsRrsigRecord? verifiedSignature = null)
        {
            Status = status;
            Issues = issues;
            VerifiedSignature = verifiedSignature;
        }

        public DnssecValidationStatus Status { get; }

        public IReadOnlyList<DnssecValidationIssue> Issues { get; }

        /// <summary>Gets the signature that verified the RRset, when the outcome is the one of an RRset and it is Secure.</summary>
        public DnsRrsigRecord? VerifiedSignature { get; }

        public static ValidationOutcome Secure(DnsRrsigRecord? verifiedSignature = null) => new(DnssecValidationStatus.Secure, [], verifiedSignature);

        public static ValidationOutcome Insecure(params DnssecValidationIssue[] issues) => new(DnssecValidationStatus.Insecure, issues);

        public static ValidationOutcome Insecure(IReadOnlyList<DnssecValidationIssue> issues) => new(DnssecValidationStatus.Insecure, issues);

        public static ValidationOutcome Bogus(params DnssecValidationIssue[] issues) => new(DnssecValidationStatus.Bogus, issues);

        public static ValidationOutcome Bogus(IReadOnlyList<DnssecValidationIssue> issues) => new(DnssecValidationStatus.Bogus, issues);

        public static ValidationOutcome Indeterminate(params DnssecValidationIssue[] issues) => new(DnssecValidationStatus.Indeterminate, issues);

        public static ValidationOutcome From(DnssecValidationStatus status, IReadOnlyList<DnssecValidationIssue> issues) => new(status, issues);
    }
}
