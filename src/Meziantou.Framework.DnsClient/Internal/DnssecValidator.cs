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
    private readonly Dictionary<string, KeyValidationResult> _keyCache = new(StringComparer.Ordinal);
    private readonly ushort _ednsUdpPayloadSize;

    /// <summary>
    /// Caps how many auxiliary queries one validation may issue. A hostile response can carry hundreds of RRSIGs with
    /// unrelated signer names, each of which would otherwise start its own walk to the root.
    /// </summary>
    private int _queryBudget = DefaultQueryBudget;
    private string? _lastQueryFailure;

    private const int DefaultQueryBudget = 48;

    /// <summary>
    /// Caps how many CNAME and DNAME links the answer chain may follow. A DNAME whose target is below its owner rewrites
    /// a name into a longer one at each link, and a chain of thousands of CNAME records fits in one response.
    /// </summary>
    internal const int MaxAnswerChainLength = 16;

    public DnssecValidator(
        Func<DnsQueryMessage, CancellationToken, Task<DnsResponseMessage>> queryAsync,
        IReadOnlyList<DnssecTrustAnchor> trustAnchors,
        TimeProvider timeProvider,
        ushort ednsUdpPayloadSize)
    {
        _queryAsync = queryAsync;
        _trustAnchors = trustAnchors;
        _timeProvider = timeProvider;
        _ednsUdpPayloadSize = ednsUdpPayloadSize;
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
        var denialKind = question.Type is DnsQueryType.DS ? DenialKind.Delegation : DenialKind.NameOrData;

        var isNameError = response.Header.ResponseCode is DnsResponseCode.NameError;
        if (!isNameError && response.Header.ResponseCode is not DnsResponseCode.NoError)
        {
            return CreateResult(DnssecValidationStatus.Indeterminate, new DnssecValidationIssue(DnssecValidationIssueCode.InvalidData, $"DNSSEC validation is not defined for response code {response.Header.ResponseCode}.", question.Name, question.Type));
        }

        var answerRrsets = GroupRrsets(response.Answers).ToArray();
        if (answerRrsets.Length is 0)
        {
            var denial = await ValidateDenialAsync(response, question.Name, question.Type, knownKeys: null, denialKind, cancellationToken).ConfigureAwait(false);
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
        // owner name, another class) would be returned to the caller under a Secure status without being checked.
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
            // RFC 6672 section 5.3.1: the CNAME synthesized from a DNAME is not signed; the DNAME it matches covers it
            if (chain.SynthesizedCnames.Contains(rrset, ReferenceEqualityComparer.Instance))
                continue;

            var verifiedSignatures = new List<DnsRrsigRecord>();
            outcomes.Add(await ValidateRrsetAsync(rrset.Records, rrset.Signatures, verifiedSignatures, cancellationToken).ConfigureAwait(false));

            // RFC 4035 5.3.4: an RRset synthesized from a wildcard needs a denial proving the queried name has no
            // exact match, otherwise a captured wildcard signature can be replayed for a name with real data. Only the
            // signatures that verified tell how the RRset was signed: a response can add RRSIGs that do not verify.
            var wildcardSignatures = GetWildcardSignatures(rrset.Name, verifiedSignatures);
            if (wildcardSignatures.Length > 0)
            {
                outcomes.Add(await ValidateWildcardDenialAsync(response, rrset, wildcardSignatures, cancellationToken).ConfigureAwait(false));
            }
        }

        // A chain that does not end with the RRset of the question type ends with a denial: an NXDOMAIN or a NODATA for
        // the last name of the chain, not for the question name
        if (!chain.IsAnswered)
        {
            var denial = await ValidateDenialAsync(response, chain.Target, question.Type, knownKeys: null, denialKind, cancellationToken).ConfigureAwait(false);
            outcomes.Add(denial.Outcome);
        }

        return ToResult(CombineAll(outcomes));
    }

    /// <param name="verifiedSignatures">When not <see langword="null"/>, receives the signatures that verified the RRset.</param>
    private async Task<ValidationOutcome> ValidateRrsetAsync(IReadOnlyList<DnsRecord> rrset, IReadOnlyList<DnsRrsigRecord> signatures, List<DnsRrsigRecord>? verifiedSignatures, CancellationToken cancellationToken)
    {
        if (rrset.Count is 0)
            return ValidationOutcome.Indeterminate(new DnssecValidationIssue(DnssecValidationIssueCode.MissingRecord, "The RRset is empty."));

        var record = rrset[0];
        if (signatures.Count is 0)
        {
            // An unsigned RRset is only acceptable in a zone that is provably unsigned. Inside a zone whose keys were
            // validated, a missing RRSIG means the signatures were stripped.
            var zone = await GetEnclosingZoneAsync(record.Name, cancellationToken).ConfigureAwait(false);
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
            if (keys.Status is not DnssecValidationStatus.Secure)
            {
                outcomes.Add(ValidationOutcome.From(keys.Status, keys.Issues));
                continue;
            }

            var outcome = VerifyRrsetWithKeys(rrset, [signature], keys.Keys);
            if (outcome.Status is DnssecValidationStatus.Secure)
            {
                verifiedSignatures?.Add(signature);
            }

            outcomes.Add(outcome);
        }

        return CombineAny(outcomes);
    }

    /// <summary>Returns the validated keys of the zone whose apex is <paramref name="zoneName"/>, the signer name of an RRSIG.</summary>
    private async Task<KeyValidationResult> GetValidatedDnsKeysAsync(string zoneName, CancellationToken cancellationToken)
    {
        var normalizedZoneName = DnssecCanonicalizer.NormalizeName(zoneName);
        var zone = await GetEnclosingZoneAsync(normalizedZoneName, cancellationToken).ConfigureAwait(false);

        // RFC 4035 5.3.1: the signer name is the apex of the zone that contains the RRset. A signed parent proved there is
        // no zone cut at this name, so there are no keys for it, whatever the response carries.
        if (zone.Status is DnssecValidationStatus.Secure && zone.ZoneName != normalizedZoneName)
        {
            return KeyValidationResult.Bogus(new DnssecValidationIssue(DnssecValidationIssueCode.InvalidData, "The RRSIG signer name is not a zone apex: the signed parent zone proves there is no delegation at this name.", DnssecCanonicalizer.ToDisplayName(normalizedZoneName), DnsQueryType.DNSKEY));
        }

        return zone;
    }

    /// <summary>
    /// Follows the chain of trust from the root down to <paramref name="name"/> and returns the zone that contains it.
    /// </summary>
    /// <remarks>
    /// The result is Secure with the validated keys of the closest enclosing signed zone, Insecure when a signed parent
    /// proves an unsigned delegation at or above the name, or Bogus/Indeterminate when the chain cannot be validated.
    /// A name is a zone apex only when the result is Secure and <see cref="KeyValidationResult.ZoneName"/> is the name.
    /// </remarks>
    private async Task<KeyValidationResult> GetEnclosingZoneAsync(string name, CancellationToken cancellationToken)
    {
        var normalizedName = DnssecCanonicalizer.NormalizeName(name);
        if (_keyCache.TryGetValue(normalizedName, out var cachedResult))
            return cachedResult;

        KeyValidationResult result;
        if (normalizedName.Length is 0)
        {
            result = await ValidateRootDnsKeysAsync(cancellationToken).ConfigureAwait(false);
        }
        else
        {
            result = await ValidateZoneCutAsync(normalizedName, cancellationToken).ConfigureAwait(false);
        }

        _keyCache[normalizedName] = result;
        return result;
    }

    private async Task<KeyValidationResult> ValidateRootDnsKeysAsync(CancellationToken cancellationToken)
    {
        var response = await TryQueryAsync(".", DnsQueryType.DNSKEY, cancellationToken).ConfigureAwait(false);
        if (response is null)
            return KeyValidationResult.Indeterminate(CreateQueryFailureIssue(".", DnsQueryType.DNSKEY));

        var keys = GetRecords<DnsDnskeyRecord>(response.Answers, "").ToArray();
        if (keys.Length is 0)
            return KeyValidationResult.Indeterminate(new DnssecValidationIssue(DnssecValidationIssueCode.MissingDnskey, "The root DNSKEY RRset is missing.", ".", DnsQueryType.DNSKEY));

        var trustedKeys = keys
            .Where(key => _trustAnchors.Any(anchor => IsTrustAnchorMatch(anchor, "", key)))
            .ToArray();
        if (trustedKeys.Length is 0)
            return KeyValidationResult.Bogus(new DnssecValidationIssue(DnssecValidationIssueCode.MissingDs, "No configured trust anchor matches the root DNSKEY RRset.", ".", DnsQueryType.DNSKEY));

        var signatures = GetSignatures(response.Answers, "", DnsQueryType.DNSKEY).ToArray();
        var validation = VerifyRrsetWithKeys(keys, signatures, trustedKeys);
        return validation.Status is DnssecValidationStatus.Secure
            ? KeyValidationResult.Secure("", keys)
            : KeyValidationResult.From(validation.Status, validation.Issues);
    }

    /// <summary>Determines whether there is a zone cut at <paramref name="zoneName"/>, below a zone whose keys are validated.</summary>
    private async Task<KeyValidationResult> ValidateZoneCutAsync(string zoneName, CancellationToken cancellationToken)
    {
        var parentZone = await GetEnclosingZoneAsync(DnssecCanonicalizer.GetParentName(zoneName), cancellationToken).ConfigureAwait(false);
        if (parentZone.Status is not DnssecValidationStatus.Secure)
            return parentZone;

        var dsResponse = await TryQueryAsync(zoneName, DnsQueryType.DS, cancellationToken).ConfigureAwait(false);
        if (dsResponse is null)
            return KeyValidationResult.Indeterminate(CreateQueryFailureIssue(zoneName, DnsQueryType.DS));

        var dsRecords = GetRecords<DnsDsRecord>(dsResponse.Answers, zoneName).ToArray();
        if (dsRecords.Length is 0)
        {
            var denial = await ValidateDenialAsync(dsResponse, zoneName, DnsQueryType.DS, parentZone.Keys, DenialKind.Delegation, cancellationToken).ConfigureAwait(false);
            if (denial.Outcome.Status is not DnssecValidationStatus.Secure)
                return KeyValidationResult.From(denial.Outcome.Status, denial.Outcome.Issues);

            // Every name of a signed zone has no DS: only the proof of a delegation without DS makes the child unsigned
            if (ProvesInsecureDelegation(zoneName, dsResponse.Header.ResponseCode is DnsResponseCode.NameError, denial.NsecRecords, denial.Nsec3Records))
                return KeyValidationResult.Insecure(new DnssecValidationIssue(DnssecValidationIssueCode.MissingDs, "The delegation is authenticated as unsigned.", DnssecCanonicalizer.ToDisplayName(zoneName), DnsQueryType.DS));

            // The signed parent proves there is no zone cut here: the name belongs to the parent zone
            return parentZone;
        }

        var dsSignatures = GetSignatures(dsResponse.Answers, zoneName, DnsQueryType.DS).ToArray();
        var dsValidation = VerifyRrsetWithKeys(dsRecords, dsSignatures, parentZone.Keys);
        if (dsValidation.Status is not DnssecValidationStatus.Secure)
            return KeyValidationResult.From(dsValidation.Status, dsValidation.Issues);

        var dnskeyResponse = await TryQueryAsync(zoneName, DnsQueryType.DNSKEY, cancellationToken).ConfigureAwait(false);
        if (dnskeyResponse is null)
            return KeyValidationResult.Indeterminate(CreateQueryFailureIssue(zoneName, DnsQueryType.DNSKEY));

        var keys = GetRecords<DnsDnskeyRecord>(dnskeyResponse.Answers, zoneName).ToArray();
        if (keys.Length is 0)
            return KeyValidationResult.Indeterminate(new DnssecValidationIssue(DnssecValidationIssueCode.MissingDnskey, "The DNSKEY RRset is missing.", zoneName, DnsQueryType.DNSKEY));

        var digestIssues = new List<DnssecValidationIssue>();
        var matchingKeys = keys.Where(key => IsDsMatch(zoneName, key, dsRecords, digestIssues)).ToArray();
        if (matchingKeys.Length is 0)
        {
            return digestIssues.Count is 0
                ? KeyValidationResult.Bogus(new DnssecValidationIssue(DnssecValidationIssueCode.DigestMismatch, "No DNSKEY matches the DS RRset.", zoneName, DnsQueryType.DNSKEY))
                : KeyValidationResult.Bogus(digestIssues);
        }

        var dnskeySignatures = GetSignatures(dnskeyResponse.Answers, zoneName, DnsQueryType.DNSKEY).ToArray();
        var dnskeyValidation = VerifyRrsetWithKeys(keys, dnskeySignatures, matchingKeys);
        return dnskeyValidation.Status is DnssecValidationStatus.Secure
            ? KeyValidationResult.Secure(zoneName, keys)
            : KeyValidationResult.From(dnskeyValidation.Status, dnskeyValidation.Issues);
    }

    /// <summary>Validates a negative answer that carries no NSEC or NSEC3 record: only a provably unsigned zone may omit them.</summary>
    private async Task<ValidationOutcome> ValidateMissingDenialAsync(string questionName, DnsQueryType questionType, IReadOnlyList<DnsDnskeyRecord>? knownKeys, CancellationToken cancellationToken)
    {
        var issue = new DnssecValidationIssue(DnssecValidationIssueCode.InvalidDenialProof, "No NSEC or NSEC3 denial records were present.", questionName, questionType);

        // The caller already validated the keys of the zone, so it is signed and must prove the denial
        if (knownKeys is not null)
            return ValidationOutcome.Bogus(issue);

        var zone = await GetEnclosingZoneAsync(questionName, cancellationToken).ConfigureAwait(false);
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
    /// records prove the latter but never the former.
    /// </param>
    private async Task<DenialProof> ValidateDenialAsync(
        DnsResponseMessage response,
        string questionName,
        DnsQueryType questionType,
        IReadOnlyList<DnsDnskeyRecord>? knownKeys,
        DenialKind denialKind,
        CancellationToken cancellationToken)
    {
        var nsecRrsets = GroupRrsets(response.Authorities)
            .Where(rrset => rrset.Type is DnsQueryType.NSEC or DnsQueryType.NSEC3)
            .ToArray();
        if (nsecRrsets.Length is 0)
        {
            // An unsigned zone legitimately has no denial records; prove the delegation is unsigned before giving up.
            return new(await ValidateMissingDenialAsync(questionName, questionType, knownKeys, cancellationToken).ConfigureAwait(false));
        }

        var outcomes = new List<ValidationOutcome>(nsecRrsets.Length);
        var nsecRecords = new List<DnsNsecRecord>();
        var nsec3Records = new List<DnsNsec3Record>();
        var boundToQuestion = false;

        foreach (var rrset in nsecRrsets)
        {
            // A denial proof only speaks for the zone that signed it. Without this check a signed NSEC/NSEC3 taken
            // from any zone the attacker controls could be replayed to deny the existence of any other name.
            if (!SignsForQuestion(rrset.Signatures, questionName))
                continue;

            var validation = knownKeys is null
                ? await ValidateRrsetAsync(rrset.Records, rrset.Signatures, verifiedSignatures: null, cancellationToken).ConfigureAwait(false)
                : VerifyRrsetWithKeys(rrset.Records, rrset.Signatures, knownKeys);
            outcomes.Add(validation);
            if (validation.Status is not DnssecValidationStatus.Secure)
                continue;

            boundToQuestion = true;
            foreach (var record in rrset.Records)
            {
                switch (record)
                {
                    case DnsNsecRecord nsec:
                        nsecRecords.Add(nsec);
                        break;

                    case DnsNsec3Record nsec3:
                        nsec3Records.Add(nsec3);
                        break;
                }
            }
        }

        if (!boundToQuestion)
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

        RemoveNsecRecordsAboveZoneCut(nsecRecords, questionName);
        var proven = response.Header.ResponseCode is DnsResponseCode.NameError
            ? ProvesNameError(questionName, nsecRecords, nsec3Records, denialKind)
            : ProvesNoData(questionName, questionType, nsecRecords, nsec3Records, denialKind);

        return proven
            ? new(ValidationOutcome.Secure(), nsecRecords, nsec3Records)
            : new(ValidationOutcome.Bogus(new DnssecValidationIssue(DnssecValidationIssueCode.InvalidDenialProof, "The denial records are signed but do not prove the requested denial.", questionName, questionType)));
    }

    /// <summary>
    /// Determines whether a wildcard-expanded answer is accompanied by a proof that the queried name has no exact match
    /// and no closer match than the wildcard that signed it (RFC 4035 section 5.3.4, RFC 5155 section 8.8).
    /// </summary>
    /// <param name="wildcardSignatures">The wildcard signatures that verified the answer.</param>
    private async Task<ValidationOutcome> ValidateWildcardDenialAsync(DnsResponseMessage response, DnsRecordRrset answer, IReadOnlyList<DnsRrsigRecord> wildcardSignatures, CancellationToken cancellationToken)
    {
        var questionName = answer.Name;
        var questionType = answer.Type;
        var nsecRrsets = GroupRrsets(response.Authorities)
            .Where(rrset => rrset.Type is DnsQueryType.NSEC or DnsQueryType.NSEC3)
            .ToArray();
        if (nsecRrsets.Length is 0)
        {
            return ValidationOutcome.Bogus(new DnssecValidationIssue(DnssecValidationIssueCode.InvalidDenialProof, "The answer was synthesized from a wildcard but the response carries no NSEC or NSEC3 proving the queried name does not exist.", questionName, questionType));
        }

        // The proof comes from the zone that synthesized the answer, the signer of the wildcard signature. A zone above it
        // knows nothing of the names below its zone cuts, yet the NSEC record of a delegation covers them in canonical
        // order, and the NSEC3 chain of the zone covers their hashes.
        var outcomes = new List<ValidationOutcome>();
        foreach (var zone in wildcardSignatures.GroupBy(signature => DnssecCanonicalizer.NormalizeName(signature.SignerName), StringComparer.Ordinal))
        {
            outcomes.Add(await ValidateWildcardDenialOfZoneAsync(nsecRrsets, questionName, questionType, zone.Key, [.. zone.Select(signature => signature.Labels).Distinct()], cancellationToken).ConfigureAwait(false));
        }

        return CombineAll(outcomes);
    }

    /// <summary>Validates the proof of a wildcard answer with the NSEC and NSEC3 records signed by the zone of the wildcard.</summary>
    /// <param name="wildcardLabels">The Labels fields of the wildcard signatures of the zone that verified the answer.</param>
    private async Task<ValidationOutcome> ValidateWildcardDenialOfZoneAsync(DnsRecordRrset[] nsecRrsets, string questionName, DnsQueryType questionType, string zoneName, IReadOnlyList<byte> wildcardLabels, CancellationToken cancellationToken)
    {
        var outcomes = new List<ValidationOutcome>(nsecRrsets.Length);
        var nsecRecords = new List<DnsNsecRecord>();
        var nsec3Records = new List<DnsNsec3Record>();

        foreach (var rrset in nsecRrsets)
        {
            if (!IsSignedBy(rrset.Signatures, zoneName))
                continue;

            var validation = await ValidateRrsetAsync(rrset.Records, rrset.Signatures, verifiedSignatures: null, cancellationToken).ConfigureAwait(false);
            outcomes.Add(validation);
            if (validation.Status is not DnssecValidationStatus.Secure)
                continue;

            foreach (var record in rrset.Records)
            {
                switch (record)
                {
                    case DnsNsecRecord nsec:
                        nsecRecords.Add(nsec);
                        break;

                    case DnsNsec3Record nsec3:
                        nsec3Records.Add(nsec3);
                        break;
                }
            }
        }

        var combined = outcomes.Count is 0
            ? ValidationOutcome.Bogus(new DnssecValidationIssue(DnssecValidationIssueCode.InvalidDenialProof, "The answer was synthesized from a wildcard but no NSEC or NSEC3 record is signed by the zone of the wildcard.", questionName, questionType))
            : CombineAll(outcomes);
        if (combined.Status is not DnssecValidationStatus.Secure)
            return combined;

        RemoveNsecRecordsAboveZoneCut(nsecRecords, questionName);
        if (!CoversName(questionName, nsecRecords, nsec3Records, DenialKind.NameOrData))
        {
            return ValidationOutcome.Bogus(new DnssecValidationIssue(DnssecValidationIssueCode.InvalidDenialProof, "The answer was synthesized from a wildcard but no NSEC or NSEC3 proves the queried name does not exist.", questionName, questionType));
        }

        // The Labels field of the RRSIG gives the closest encloser of the wildcard that answered. The proof must show that
        // no name exists between it and the queried name: otherwise the signature of a wildcard higher in the tree could
        // be replayed for a name below an existing parent, which the wildcard does not answer.
        foreach (var labels in wildcardLabels)
        {
            var closestEncloser = GetAncestorWithLabels(questionName, labels);
            if (!ProvesWildcardClosestEncloser(questionName, closestEncloser, nsecRecords, nsec3Records))
            {
                return ValidationOutcome.Bogus(new DnssecValidationIssue(DnssecValidationIssueCode.InvalidDenialProof, "The answer was synthesized from a wildcard but the NSEC or NSEC3 records do not prove that the wildcard of the signature is the one that answers the queried name.", questionName, questionType));
            }
        }

        return ValidationOutcome.Secure();
    }

    /// <summary>
    /// Determines whether the denial records prove that <paramref name="closestEncloser"/> is the closest encloser of
    /// <paramref name="name"/>: the NSEC that covers the name shows no deeper existing ancestor (RFC 4035 section 5.3.4),
    /// or an NSEC3 covers the next closer name (RFC 5155 section 8.8).
    /// </summary>
    private static bool ProvesWildcardClosestEncloser(string name, string closestEncloser, List<DnsNsecRecord> nsecRecords, List<DnsNsec3Record> nsec3Records)
    {
        if (nsecRecords.Count > 0)
        {
            var nsecClosestEncloser = GetClosestEncloser(name, nsecRecords, []);
            if (nsecClosestEncloser is not null && DnssecCanonicalizer.CompareCanonicalNames(nsecClosestEncloser, closestEncloser) is 0)
                return true;
        }

        var nextCloser = GetNextCloserName(name, closestEncloser);
        return nsec3Records.Any(nsec3 => IsOptOutUsable(nsec3, DenialKind.NameOrData) && Nsec3Covers(nsec3, nextCloser));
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

    /// <summary>Determines whether every signature on a denial RRset was made by the zone whose apex is <paramref name="zoneName"/>.</summary>
    private static bool IsSignedBy(IReadOnlyList<DnsRrsigRecord> signatures, string zoneName)
    {
        return signatures.Count > 0
            && signatures.All(signature => DnssecCanonicalizer.CompareCanonicalNames(signature.SignerName, zoneName) is 0);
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
    /// child zone.
    /// </summary>
    private static bool ProvesTypeAbsent(IReadOnlyList<DnsQueryType> types, DnsQueryType type)
    {
        return (type is DnsQueryType.DS || !IsDelegation(types))
            && !types.Contains(type)
            && !types.Contains(DnsQueryType.CNAME);
    }

    /// <summary>Determines whether the NSEC or NSEC3 record is the one of a delegation in the parent zone: NS without SOA.</summary>
    private static bool IsDelegation(IReadOnlyList<DnsQueryType> types)
    {
        return types.Contains(DnsQueryType.NS) && !types.Contains(DnsQueryType.SOA);
    }

    private ValidationOutcome VerifyRrsetWithKeys(IReadOnlyList<DnsRecord> rrset, IReadOnlyList<DnsRrsigRecord> signatures, IReadOnlyList<DnsDnskeyRecord> keys)
    {
        if (rrset.Count is 0)
            return ValidationOutcome.Indeterminate(new DnssecValidationIssue(DnssecValidationIssueCode.MissingRecord, "The RRset is empty."));

        var record = rrset[0];
        if (signatures.Count is 0)
            return ValidationOutcome.Bogus(new DnssecValidationIssue(DnssecValidationIssueCode.MissingRrsig, "The RRset does not contain a matching RRSIG.", record.Name, record.RecordType));

        var outcomes = new List<ValidationOutcome>(signatures.Count);
        foreach (var signature in signatures)
        {
            outcomes.Add(VerifySignature(rrset, signature, keys));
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

    private ValidationOutcome VerifySignature(IReadOnlyList<DnsRecord> rrset, DnsRrsigRecord signature, IReadOnlyList<DnsDnskeyRecord> keys)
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
            .Where(key => IsDnskeyUsableForZoneSigning(key) && key.Algorithm == signature.Algorithm && DnssecCanonicalizer.ComputeKeyTag(key) == signature.KeyTag)
            .ToArray();
        if (candidateKeys.Length is 0)
        {
            return ValidationOutcome.Bogus(new DnssecValidationIssue(DnssecValidationIssueCode.MissingDnskey, "No DNSKEY matches the RRSIG key tag and algorithm.", record.Name, record.RecordType));
        }

        var signedData = DnssecCanonicalizer.GetSignedData(rrset, signature);
        foreach (var key in candidateKeys)
        {
            var verification = DnssecCrypto.VerifySignature(key, signedData, signature.Signature);
            if (verification is DnssecSignatureVerificationStatus.Valid)
                return ValidationOutcome.Secure();

            if (verification is DnssecSignatureVerificationStatus.UnsupportedAlgorithm)
            {
                return ValidationOutcome.Indeterminate(new DnssecValidationIssue(DnssecValidationIssueCode.UnsupportedAlgorithm, $"DNSSEC algorithm {key.Algorithm} is not supported.", record.Name, record.RecordType));
            }
        }

        return ValidationOutcome.Bogus(new DnssecValidationIssue(DnssecValidationIssueCode.SignatureVerificationFailed, "No RRSIG signature could be verified with the matching DNSKEY.", record.Name, record.RecordType));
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
#pragma warning disable CA1031 // Any failure to fetch a chain record is an Indeterminate verdict, not an exception.
        catch (Exception ex)
        {
            _lastQueryFailure = $"The query for {DnssecCanonicalizer.ToDisplayName(name)} {type} failed: {ex.Message}";
            return null;
        }
#pragma warning restore CA1031
    }

    private DnssecValidationIssue CreateQueryFailureIssue(string name, DnsQueryType type)
    {
        var message = _lastQueryFailure ?? $"The query budget was exhausted before {DnssecCanonicalizer.ToDisplayName(name)} {type} could be resolved.";
        var code = _lastQueryFailure is null ? DnssecValidationIssueCode.QueryBudgetExceeded : DnssecValidationIssueCode.ChainQueryFailed;
        _lastQueryFailure = null;
        return new DnssecValidationIssue(code, message, DnssecCanonicalizer.ToDisplayName(name), type);
    }

    /// <summary>Proves that the name exists but carries no record of the queried type (RFC 4035 section 5.4, RFC 5155 section 8.5/8.6).</summary>
    private static bool ProvesNoData(string questionName, DnsQueryType questionType, IReadOnlyList<DnsNsecRecord> nsecRecords, IReadOnlyList<DnsNsec3Record> nsec3Records, DenialKind denialKind)
    {
        foreach (var nsec in nsecRecords)
        {
            if (DnssecCanonicalizer.CompareCanonicalNames(nsec.Name, questionName) is 0)
                return ProvesTypeAbsent(nsec.TypeBitMaps, questionType);
        }

        foreach (var nsec3 in nsec3Records)
        {
            if (Nsec3Matches(nsec3, questionName))
                return ProvesTypeAbsent(nsec3.TypeBitMaps, questionType);
        }

        if (ProvesWildcardNoData(questionName, questionType, nsecRecords, nsec3Records, denialKind))
            return true;

        // RFC 5155 section 8.6: a NODATA proof for a name covered by an opt-out span is only valid for DS queries.
        if (denialKind is DenialKind.Delegation && questionType is DnsQueryType.DS)
            return CoversName(questionName, nsecRecords, nsec3Records, denialKind);

        return false;
    }

    /// <summary>
    /// Proves a NODATA answered by a wildcard: the name does not exist, and the wildcard at its closest encloser, which
    /// would answer it, has no record of the type (RFC 4035 section 3.1.3.4, RFC 5155 section 8.7).
    /// </summary>
    private static bool ProvesWildcardNoData(string questionName, DnsQueryType questionType, IReadOnlyList<DnsNsecRecord> nsecRecords, IReadOnlyList<DnsNsec3Record> nsec3Records, DenialKind denialKind)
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
                    return ProvesTypeAbsent(nsec.TypeBitMaps, questionType);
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
                    return ProvesTypeAbsent(nsec3.TypeBitMaps, questionType);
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
    private static bool ProvesNameError(string questionName, IReadOnlyList<DnsNsecRecord> nsecRecords, IReadOnlyList<DnsNsec3Record> nsec3Records, DenialKind denialKind)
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
    private static bool CoversName(string name, IReadOnlyList<DnsNsecRecord> nsecRecords, IReadOnlyList<DnsNsec3Record> nsec3Records, DenialKind denialKind)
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
    private static string? GetClosestEncloser(string questionName, IReadOnlyList<DnsNsecRecord> nsecRecords, IReadOnlyList<DnsNsec3Record> nsec3Records)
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
    private static string? GetNsec3ClosestEncloser(string name, IReadOnlyList<DnsNsec3Record> nsec3Records)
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
    private static bool? MatchesClosestEncloser(string name, IReadOnlyList<DnsNsec3Record> nsec3Records)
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
    private static bool ProvesInsecureDelegation(string name, bool isNameError, IReadOnlyList<DnsNsecRecord> nsecRecords, IReadOnlyList<DnsNsec3Record> nsec3Records)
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

        var closestEncloser = GetNsec3ClosestEncloser(name, nsec3Records);
        if (closestEncloser is null)
            return false;

        var nextCloser = GetNextCloserName(name, closestEncloser);
        return nsec3Records.Any(nsec3 => IsOptOut(nsec3) && Nsec3Covers(nsec3, nextCloser));

        static bool IsUnsignedDelegation(IReadOnlyList<DnsQueryType> types)
        {
            return IsDelegation(types) && !types.Contains(DnsQueryType.DS);
        }
    }

    private static string? Deeper(string? left, string right)
    {
        if (left is null)
            return right;

        return DnssecCanonicalizer.CountLabels(right) > DnssecCanonicalizer.CountLabels(left) ? right : left;
    }

    private static bool Nsec3Matches(DnsNsec3Record record, string name)
    {
        var ownerHash = GetNsec3OwnerHash(record);
        if (ownerHash.Length is 0)
            return false;

        var hash = DnssecCanonicalizer.ComputeNsec3Hash(name, record);
        return hash.Length > 0 && ownerHash.AsSpan().SequenceEqual(hash);
    }

    private static bool Nsec3Covers(DnsNsec3Record record, string name)
    {
        var ownerHash = GetNsec3OwnerHash(record);
        if (ownerHash.Length is 0)
            return false;

        var hash = DnssecCanonicalizer.ComputeNsec3Hash(name, record);
        return hash.Length > 0 && DnssecCanonicalizer.Nsec3Covers(ownerHash, record.NextHashedOwnerName, hash);
    }

    /// <summary>
    /// RFC 5155 section 6: an NSEC3 with the Opt-Out flag set only proves that no *signed delegation* exists in its
    /// span. Unsigned names may exist there, so it can never prove that a name does not exist.
    /// </summary>
    private static bool IsOptOutUsable(DnsNsec3Record record, DenialKind denialKind)
    {
        return !IsOptOut(record) || denialKind is DenialKind.Delegation;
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
        var synthesizedCnames = new List<DnsRecordRrset>();
        var target = DnssecCanonicalizer.NormalizeName(question.Name);
        var visited = new HashSet<string>(StringComparer.Ordinal);
        var candidates = rrsets.Where(rrset => rrset.RecordClass == question.QueryClass).ToArray();
        var links = 0;

        while (visited.Add(target))
        {
            if (links++ > MaxAnswerChainLength)
                return new(selected, synthesizedCnames, target, IsAnswered: false, IsTooLong: true);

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

            if (synthesizedTarget is not null && (cname is null || (cnameTarget is not null && DnssecCanonicalizer.CompareCanonicalNames(cnameTarget, synthesizedTarget) is 0)))
            {
                if (cname is not null)
                {
                    selected.Add(cname);
                    synthesizedCnames.Add(cname);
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

    /// <summary>
    /// Returns the signatures that verified an RRset as synthesized from a wildcard: the ones that cover fewer labels than
    /// the owner name has (RFC 4035 section 5.3.4). Empty when no wildcard signature verified the RRset.
    /// </summary>
    private static DnsRrsigRecord[] GetWildcardSignatures(string ownerName, IReadOnlyList<DnsRrsigRecord> verifiedSignatures)
    {
        var ownerLabels = DnssecCanonicalizer.CountLabels(ownerName);
        return verifiedSignatures
            .Where(signature => signature.Labels < ownerLabels)
            .ToArray();
    }

    private static IEnumerable<DnsRecordRrset> GroupRrsets(IReadOnlyList<DnsRecord> records)
    {
        return records
            .Where(record => record is not DnsRrsigRecord and not DnsOptRecord)
            .GroupBy(record => new RrsetKey(DnssecCanonicalizer.NormalizeName(record.Name), record.RecordType, record.RecordClass))
            .Select(group => new DnsRecordRrset(
                group.Key.Name,
                group.Key.Type,
                group.Key.RecordClass,
                group.ToArray(),
                GetSignatures(records, group.Key.Name, group.Key.Type).Where(signature => signature.RecordClass == group.Key.RecordClass).ToArray()));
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

    private static bool IsTrustAnchorMatch(DnssecTrustAnchor anchor, string ownerName, DnsDnskeyRecord key)
    {
        return IsDnskeyUsableForZoneSigning(key)
            && DnssecCanonicalizer.NormalizeName(anchor.Name) == DnssecCanonicalizer.NormalizeName(ownerName)
            && anchor.KeyTag == DnssecCanonicalizer.ComputeKeyTag(key)
            && anchor.Algorithm == key.Algorithm
            && DnssecCanonicalizer.IsSupportedDigest(anchor.DigestType)
            && DnssecCanonicalizer.ComputeDigest(ownerName, key, anchor.DigestType).AsSpan().SequenceEqual(anchor.Digest.Span);
    }

    private static bool IsDsMatch(string ownerName, DnsDnskeyRecord key, IReadOnlyList<DnsDsRecord> dsRecords, List<DnssecValidationIssue> issues)
    {
        if (!IsDnskeyUsableForZoneSigning(key))
            return false;

        foreach (var ds in dsRecords)
        {
            if (ds.KeyTag != DnssecCanonicalizer.ComputeKeyTag(key) || ds.Algorithm != key.Algorithm)
                continue;

            if (!DnssecCanonicalizer.IsSupportedDigest(ds.DigestType))
            {
                issues.Add(new DnssecValidationIssue(DnssecValidationIssueCode.UnsupportedDigest, $"DS digest type {ds.DigestType} is not supported.", ownerName, DnsQueryType.DS));
                continue;
            }

            if (DnssecCanonicalizer.ComputeDigest(ownerName, key, ds.DigestType).AsSpan().SequenceEqual(ds.Digest))
                return true;

            issues.Add(new DnssecValidationIssue(DnssecValidationIssueCode.DigestMismatch, "The DS digest does not match the DNSKEY.", ownerName, DnsQueryType.DNSKEY));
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

    private sealed record DnsRecordRrset(string Name, DnsQueryType Type, DnsQueryClass RecordClass, IReadOnlyList<DnsRecord> Records, IReadOnlyList<DnsRrsigRecord> Signatures);

    /// <summary>
    /// The RRsets on the path from the question name to its answer, the CNAMEs among them that are synthesized from a
    /// DNAME, and the last name of that path.
    /// </summary>
    private sealed record AnswerChain(IReadOnlyList<DnsRecordRrset> Rrsets, IReadOnlyList<DnsRecordRrset> SynthesizedCnames, string Target, bool IsAnswered, bool IsTooLong);

    /// <summary>The outcome of a denial of existence, and the validated NSEC and NSEC3 records when it is Secure.</summary>
    private sealed class DenialProof
    {
        public DenialProof(ValidationOutcome outcome)
            : this(outcome, [], [])
        {
        }

        public DenialProof(ValidationOutcome outcome, IReadOnlyList<DnsNsecRecord> nsecRecords, IReadOnlyList<DnsNsec3Record> nsec3Records)
        {
            Outcome = outcome;
            NsecRecords = nsecRecords;
            Nsec3Records = nsec3Records;
        }

        public ValidationOutcome Outcome { get; }

        public IReadOnlyList<DnsNsecRecord> NsecRecords { get; }

        public IReadOnlyList<DnsNsec3Record> Nsec3Records { get; }
    }

    private sealed class KeyValidationResult
    {
        private KeyValidationResult(DnssecValidationStatus status, IReadOnlyList<DnssecValidationIssue> issues, IReadOnlyList<DnsDnskeyRecord> keys, string zoneName = "")
        {
            Status = status;
            Issues = issues;
            Keys = keys;
            ZoneName = zoneName;
        }

        public DnssecValidationStatus Status { get; }

        /// <summary>Gets the normalized name of the apex of the zone whose keys these are, when the status is Secure.</summary>
        public string ZoneName { get; }

        public IReadOnlyList<DnssecValidationIssue> Issues { get; }

        public IReadOnlyList<DnsDnskeyRecord> Keys { get; }

        public static KeyValidationResult Secure(string zoneName, IReadOnlyList<DnsDnskeyRecord> keys) => new(DnssecValidationStatus.Secure, [], keys, zoneName);

        public static KeyValidationResult Insecure(params DnssecValidationIssue[] issues) => new(DnssecValidationStatus.Insecure, issues, []);

        public static KeyValidationResult Insecure(IReadOnlyList<DnssecValidationIssue> issues) => new(DnssecValidationStatus.Insecure, issues, []);

        public static KeyValidationResult Bogus(params DnssecValidationIssue[] issues) => new(DnssecValidationStatus.Bogus, issues, []);

        public static KeyValidationResult Bogus(IReadOnlyList<DnssecValidationIssue> issues) => new(DnssecValidationStatus.Bogus, issues, []);

        public static KeyValidationResult Indeterminate(params DnssecValidationIssue[] issues) => new(DnssecValidationStatus.Indeterminate, issues, []);

        public static KeyValidationResult From(DnssecValidationStatus status, IReadOnlyList<DnssecValidationIssue> issues) => new(status, issues, []);
    }

    private sealed class ValidationOutcome
    {
        private ValidationOutcome(DnssecValidationStatus status, IReadOnlyList<DnssecValidationIssue> issues)
        {
            Status = status;
            Issues = issues;
        }

        public DnssecValidationStatus Status { get; }

        public IReadOnlyList<DnssecValidationIssue> Issues { get; }

        public static ValidationOutcome Secure() => new(DnssecValidationStatus.Secure, []);

        public static ValidationOutcome Insecure(params DnssecValidationIssue[] issues) => new(DnssecValidationStatus.Insecure, issues);

        public static ValidationOutcome Insecure(IReadOnlyList<DnssecValidationIssue> issues) => new(DnssecValidationStatus.Insecure, issues);

        public static ValidationOutcome Bogus(params DnssecValidationIssue[] issues) => new(DnssecValidationStatus.Bogus, issues);

        public static ValidationOutcome Bogus(IReadOnlyList<DnssecValidationIssue> issues) => new(DnssecValidationStatus.Bogus, issues);

        public static ValidationOutcome Indeterminate(params DnssecValidationIssue[] issues) => new(DnssecValidationStatus.Indeterminate, issues);

        public static ValidationOutcome From(DnssecValidationStatus status, IReadOnlyList<DnssecValidationIssue> issues) => new(status, issues);
    }
}
