---
title: DNSSEC
description: Request DNSSEC records, read the resolver's validation flag, or validate the chain of trust locally against the root anchors.
---

DNSSEC signs DNS records, so a client can check that an answer comes from the owner of the zone and was not modified on the way. The client offers three levels:

| Level | Option | What you get |
| --- | --- | --- |
| Nothing | (default) | The answer, without signatures. |
| Signatures | `DnssecOk = true` | The answer with its RRSIG records, and the AD flag of the resolver. You check the signatures yourself, or trust the resolver. |
| Local validation | `DnssecValidationMode = DnssecValidationMode.Local` | The client checks the chain of trust from the root anchors, and reports the result in [DnssecValidationResult](cref:Meziantou.Framework.DnsClient.Response.DnssecValidationResult). |

The examples use `dns.example.net` for the resolver you use; it must return DNSSEC records (most public resolvers do).

## Request the signatures

[DnssecOk](cref:Meziantou.Framework.DnsClient.DnsClientOptions.DnssecOk) sets the DNSSEC OK (DO) flag of the EDNS record, so the resolver adds the RRSIG records to the answer. `Header.AuthenticatedData` is the AD flag: the resolver says that it validated the answer:

<!-- ref:../../../samples/Meziantou.Framework.DnsClient.Samples/ReadmeExamples.cs;region=DnsClient_DnssecRecords;format=md-fenced-code-block;dedent=true -->
```csharp
// Sets the DNSSEC OK flag, so the resolver returns the signatures with the answer
using var client = new DnsClient("https://dns.example.net/dns-query", DnsClientProtocol.Https, new DnsClientOptions
{
    DnssecOk = true,
});

var response = await client.QueryAsync("example.com", DnsQueryType.A);

// The AD flag: the resolver says it validated the answer. The client does not check it.
var validatedByResolver = response.Header.AuthenticatedData;

foreach (var signature in response.Answers.OfType<DnsRrsigRecord>())
{
    Console.WriteLine($"{signature.TypeCovered} signed by {signature.SignerName} (key {signature.KeyTag})");
}
```
<!-- endref -->

The AD flag is only as trustworthy as the resolver and the path to it: anyone who can modify the response can set it. Rely on it only over an encrypted transport to a resolver you trust, or validate locally.

To read the keys and the delegation records themselves, query them: [DnsQueryType.DNSKEY](cref:Meziantou.Framework.DnsClient.Query.DnsQueryType.DNSKEY) returns [DnsDnskeyRecord](cref:Meziantou.Framework.DnsClient.Response.Records.DnsDnskeyRecord), [DnsQueryType.DS](cref:Meziantou.Framework.DnsClient.Query.DnsQueryType.DS) returns [DnsDsRecord](cref:Meziantou.Framework.DnsClient.Response.Records.DnsDsRecord), and NSEC and NSEC3 records come with negative answers.

## Validate locally

With [DnssecValidationMode.Local](cref:Meziantou.Framework.DnsClient.DnssecValidationMode.Local), the client validates every response: it checks the signatures of the answer, then queries the DNSKEY and DS records of each zone up to the root, and compares the root keys with the trust anchors:

<!-- ref:../../../samples/Meziantou.Framework.DnsClient.Samples/ReadmeExamples.cs;region=DnsClient_LocalDnssecValidation;format=md-fenced-code-block;dedent=true -->
```csharp
using var client = new DnsClient("https://dns.example.net/dns-query", DnsClientProtocol.Https, new DnsClientOptions
{
    DnssecValidationMode = DnssecValidationMode.Local,
});

var response = await client.QueryAsync("example.com", DnsQueryType.A);
var validation = response.DnssecValidationResult;
switch (validation.Status)
{
    case DnssecValidationStatus.Secure:
        // Signed by a chain of trust that starts at the root anchors, and answers the question
        break;

    case DnssecValidationStatus.Insecure:
        // The zone is provably unsigned
        break;

    case DnssecValidationStatus.Bogus:
    case DnssecValidationStatus.Indeterminate:
        foreach (var issue in validation.Issues)
        {
            Console.WriteLine($"{issue.Code} {issue.Name} {issue.RecordType}: {issue.Message}");
        }

        break;
}
```
<!-- endref -->

| [DnssecValidationStatus](cref:Meziantou.Framework.DnsClient.Response.DnssecValidationStatus) | Meaning |
| --- | --- |
| [Secure](cref:Meziantou.Framework.DnsClient.Response.DnssecValidationStatus.Secure) | The answer is signed by a chain of trust that starts at the trust anchors, and it answers the question that was asked. See [What Secure covers](#what-secure-covers). |
| [Insecure](cref:Meziantou.Framework.DnsClient.Response.DnssecValidationStatus.Insecure) | The zone is provably unsigned: a signed parent proves that it delegates the zone without a DS record, or only with DS records the client does not support. A zone whose NSEC3 records use too many iterations is treated as unsigned too. |
| [Bogus](cref:Meziantou.Framework.DnsClient.Response.DnssecValidationStatus.Bogus) | Validation failed: a signature is wrong or expired, a record is missing, or a denial of existence does not hold. |
| [Indeterminate](cref:Meziantou.Framework.DnsClient.Response.DnssecValidationStatus.Indeterminate) | Validation could not be completed, for instance because a query of the chain failed, a limit of the client was reached, or no trust anchor covers the name. |
| [NotValidated](cref:Meziantou.Framework.DnsClient.Response.DnssecValidationStatus.NotValidated) | Local validation is off. |

- The client does not reject a [Bogus](cref:Meziantou.Framework.DnsClient.Response.DnssecValidationStatus.Bogus) response: it returns it with the status. Decide what to do with it, usually treat it as a failure.
- [Issues](cref:Meziantou.Framework.DnsClient.Response.DnssecValidationResult.Issues) explains the status: each [DnssecValidationIssue](cref:Meziantou.Framework.DnsClient.Response.DnssecValidationIssue) has a [Code](cref:Meziantou.Framework.DnsClient.Response.DnssecValidationIssue.Code) ([SignatureExpired](cref:Meziantou.Framework.DnsClient.Response.DnssecValidationIssueCode.SignatureExpired), [MissingDs](cref:Meziantou.Framework.DnsClient.Response.DnssecValidationIssueCode.MissingDs), [DigestMismatch](cref:Meziantou.Framework.DnsClient.Response.DnssecValidationIssueCode.DigestMismatch), ...), a [Message](cref:Meziantou.Framework.DnsClient.Response.DnssecValidationIssue.Message), and the [Name](cref:Meziantou.Framework.DnsClient.Response.DnssecValidationIssue.Name) and [RecordType](cref:Meziantou.Framework.DnsClient.Response.DnssecValidationIssue.RecordType) concerned.
- When the server does not answer a query that the validation needs, the status is [Indeterminate](cref:Meziantou.Framework.DnsClient.Response.DnssecValidationStatus.Indeterminate), even if the answer has a wrong signature: nothing tells whether the zone is signed, and RFC 4035 (section 4.3) keeps [Bogus](cref:Meziantou.Framework.DnsClient.Response.DnssecValidationStatus.Bogus) for the answers that must be signed. An attacker who can change the answer can also drop these queries, so do not trust an [Indeterminate](cref:Meziantou.Framework.DnsClient.Response.DnssecValidationStatus.Indeterminate) answer more than a [Bogus](cref:Meziantou.Framework.DnsClient.Response.DnssecValidationStatus.Bogus) one.
- Negative answers (NXDOMAIN and NODATA) are validated too, with their NSEC or NSEC3 proofs.

### What Secure covers

A [Secure](cref:Meziantou.Framework.DnsClient.Response.DnssecValidationStatus.Secure) status is about the question of the response and its answer section:

- The answer section holds the chain from the question name to the answer, in the class of the question: the CNAME and DNAME records to follow, then the RRset of the question type. Each RRset of the chain is signed by a chain of trust that starts at the trust anchors. An answer section with any other RRset (another name, another type, or another class) or with an OPT pseudo-record (which only belongs to the additional section) is [Bogus](cref:Meziantou.Framework.DnsClient.Response.DnssecValidationStatus.Bogus), with the issue [InvalidData](cref:Meziantou.Framework.DnsClient.Response.DnssecValidationIssueCode.InvalidData): it was not validated, so it is not returned under a Secure status. For a Secure response, every record of [Answers](cref:Meziantou.Framework.DnsClient.Response.DnsResponseMessage.Answers) was validated, and [GetIPAddresses](cref:Meziantou.Framework.DnsClient.Response.DnsRecordExtensions.GetIPAddresses) returns only validated addresses.
- Every RRset of the name answers a query for [ANY](cref:Meziantou.Framework.DnsClient.Query.DnsQueryType.ANY): each one in the answer section is validated, a CNAME is not followed, and a name that has any record is not a NODATA. A server can leave some of the RRsets of the name out (RFC 8482), which does not change the status (RFC 6840 section 4.2).
- RRSIG records are not signed, so the answer to a query for [RRSIG](cref:Meziantou.Framework.DnsClient.Query.DnsQueryType.RRSIG) cannot be validated: it is [Bogus](cref:Meziantou.Framework.DnsClient.Response.DnssecValidationStatus.Bogus) in a signed zone. Query the type that the signatures cover instead.
- The CNAME a server synthesizes from a DNAME has no signature (RFC 6672). It is accepted when it points to the name the validated DNAME gives, and validated with its own signature otherwise. When the server omits it, the chain goes on to the name the DNAME gives.
- The chain follows at most 16 CNAME and DNAME redirections: a longer chain is [Bogus](cref:Meziantou.Framework.DnsClient.Response.DnssecValidationStatus.Bogus), with the issue [InvalidData](cref:Meziantou.Framework.DnsClient.Response.DnssecValidationIssueCode.InvalidData). A DNAME is not followed when the name it gives is longer than 255 bytes (RFC 6672 section 2.2).
- An answer synthesized from a wildcard comes with the proof that the queried name does not exist, and that no name exists between it and the wildcard of the signature: the signature of `*.example.com` does not answer `x.a.example.com` when `a.example.com` exists (RFC 4035 section 5.3.4, RFC 5155 section 8.8). The signatures that verify tell whether the answer comes from a wildcard: an extra RRSIG that does not verify does not remove the need for the proof. The proof is signed by the zone of the wildcard: a parent zone knows nothing of the names of a child zone.
- An NXDOMAIN or NODATA answer comes with the NSEC or NSEC3 records that prove it. With NSEC3, an NXDOMAIN proves the closest existing parent of the name, that the name one label below it does not exist, and that the parent has no wildcard (RFC 5155 section 8.4). With NSEC as with NSEC3, the wildcard of that parent must fall in a gap of the proof: an NSEC or NSEC3 record owned by the wildcard shows that it exists, so it answers the name. When the answer section has a CNAME or DNAME chain that does not end with the RRset of the question type, the NXDOMAIN or NODATA is proven for the last name of the chain. An NXDOMAIN response whose answer section answers the question is Bogus. A NODATA for a name that only a wildcard answers proves that the name does not exist and that the wildcard has no record of the type. A name without records but with names below it (an empty non-terminal: `b.example.com` when only `a.b.example.com` has records) exists: the NSEC record that covers it and whose next name is below it proves the NODATA, but not an NXDOMAIN (RFC 4592 section 2.2.2).
- When the NSEC3 record that covers the name has the Opt-Out flag, the zone does not tell whether the name is an unsigned delegation: the status is [Insecure](cref:Meziantou.Framework.DnsClient.Response.DnssecValidationStatus.Insecure), with the issue [Nsec3OptOut](cref:Meziantou.Framework.DnsClient.Response.DnssecValidationIssueCode.Nsec3OptOut) (RFC 5155 sections 8.4 and 9.2). The names that do not exist in zones with many unsigned delegations, such as `.com` and `.org`, are in this case. So is a [DS](cref:Meziantou.Framework.DnsClient.Query.DnsQueryType.DS) query for an unsigned delegation of these zones (RFC 5155 section 8.6).
- The NSEC3 records with an unknown hash algorithm or an unknown flag are ignored, and so are the ones whose parameters (iterations and salt) differ from the ones of the first record of the zone (RFC 5155 section 8.2).
- The NSEC or NSEC3 record of a delegation (the NS type without the SOA type) comes from the parent zone: it proves nothing about the names below the delegation, which are in the child zone, and at its own name, it only proves that there is no DS record. The record of a DNAME proves nothing about the names below it, which the DNAME redirects (RFC 6840 section 4.1). Without these rules, the parent zone's NSEC record of `child.example.com` would deny `www.child.example.com`, which comes after it in canonical order.
- The NSEC and NSEC3 records of a proof come from one zone: the records that a zone signs prove the whole denial by themselves, without the ones of another zone. An NSEC3 record whose owner name is not directly below the zone that signs it is ignored. Without this rule, an NSEC3 record of `example.com` could hide a name of the signed zone `child.example.com`, as the hash of any name falls in a gap of the records of `example.com`.
- The DS record of a zone is in its parent zone, so the NSEC or NSEC3 record of the apex of the zone (the SOA type) does not prove that the zone has no DS record: the answer to a DS query is then [Bogus](cref:Meziantou.Framework.DnsClient.Response.DnssecValidationStatus.Bogus). Otherwise, an attacker could use this record, which is genuine, to hide the DS record of a signed zone.
- The authority and additional sections are not covered, except for the NSEC and NSEC3 records of the proofs: the NS records of a referral and the glue addresses are not validated.

An unsigned RRset is [Insecure](cref:Meziantou.Framework.DnsClient.Response.DnssecValidationStatus.Insecure) only when a signed parent proves an unsigned delegation at or above its name: the NSEC or NSEC3 record of the delegation has the NS type and neither the SOA nor the DS type, or an opt-out NSEC3 covers it (RFC 6840 section 4.4, RFC 5155 section 8.9). No name of a signed zone has a DS record but its delegations, so the proof that a name has no DS record does not make it unsigned when the name is not a delegation. In a signed zone, these are [Bogus](cref:Meziantou.Framework.DnsClient.Response.DnssecValidationStatus.Bogus): an RRset without RRSIG, a negative answer without NSEC or NSEC3 records, an RRSIG whose signer name is not the apex of a zone, an RRSIG whose Labels field is greater than the number of labels of its owner name (RFC 4035 section 5.3.1), and the RRSIG of an NSEC or NSEC3 record whose Labels field is lower than the number of labels of its owner name, a leading `*` label not counted. Such an RRSIG is the signature of a wildcard, and NSEC and NSEC3 records are never synthesized from a wildcard (RFC 4592 section 4.7): without this rule, the NSEC record of `*.example.com` could be published under another name to deny its records.

The zone that contains the name decides between [Insecure](cref:Meziantou.Framework.DnsClient.Response.DnssecValidationStatus.Insecure) and [Bogus](cref:Meziantou.Framework.DnsClient.Response.DnssecValidationStatus.Bogus), not the signer name of the RRSIG, which is a part of the response. When a trust anchor makes `signed.example.com` a signed zone below an unsigned `example.com`, a record of `signed.example.com` with an RRSIG of `example.com` is [Bogus](cref:Meziantou.Framework.DnsClient.Response.DnssecValidationStatus.Bogus). The DS record of a zone, and the NSEC or NSEC3 record of its delegation, are in the parent zone: an unsigned DS answer is [Insecure](cref:Meziantou.Framework.DnsClient.Response.DnssecValidationStatus.Insecure) only when the parent zone is unsigned.

### How it works

- Local validation sets the DO flag, so the resolver returns the signatures, and the CD (checking disabled) flag, so it returns the records even when its own validation fails: the client wants to judge for itself.
- The chain queries go to the same server, over the same transport, as the query. A validation sends at most 48 of them; past that, the status is [Indeterminate](cref:Meziantou.Framework.DnsClient.Response.DnssecValidationStatus.Indeterminate) with the issue [QueryBudgetExceeded](cref:Meziantou.Framework.DnsClient.Response.DnssecValidationIssueCode.QueryBudgetExceeded).
- A client keeps the validated chain of trust for its next queries: the keys of the signed zones, the unsigned delegations and the names that are not a delegation. The next answer of a zone needs no chain query. An entry expires with the first of the records and signatures it rests on, and after one day at most. The client keeps 1024 names at most, and drops the least recently used. Failures are not kept. Simultaneous queries share the chain queries they have in common: when one is canceled, the others go on. Reuse the client to benefit from it.
- The work of a validation is limited, because the owner of a zone can choose its records to make it expensive. Past a limit, the status is [Indeterminate](cref:Meziantou.Framework.DnsClient.Response.DnssecValidationStatus.Indeterminate) with the issue [ValidationLimitExceeded](cref:Meziantou.Framework.DnsClient.Response.DnssecValidationIssueCode.ValidationLimitExceeded):

  | Limit | Value |
  | --- | --- |
  | Keys tried for one signature, when several keys of the zone have its key tag | 4 |
  | Signature checks that fail | 16 |
  | Signature checks | 128 |
  | NSEC3 records in a response | 16 |

- NSEC3 records with more than 50 iterations are not used. When they are the proof of the zone and their signatures are valid, the zone is treated as unsigned: the status is [Insecure](cref:Meziantou.Framework.DnsClient.Response.DnssecValidationStatus.Insecure) with the issue [UnsupportedNsec3Iterations](cref:Meziantou.Framework.DnsClient.Response.DnssecValidationIssueCode.UnsupportedNsec3Iterations) (RFC 9276 section 3.2).
- The TTL of the validated records and of their RRSIG records is lowered to what the signature allows: its original TTL and the time before it expires (RFC 4035 section 5.3.3). A cache can rely on [TimeToLive](cref:Meziantou.Framework.DnsClient.Response.DnsRecord.TimeToLive).
- [Timeout](cref:Meziantou.Framework.DnsClient.DnsClientOptions.Timeout) covers the query and its whole validation, chain queries included: raise it when you validate locally. A validation that runs out of time throws `TimeoutException`.
- It requires EDNS: creating a client with `EnableEdns = false` and local validation throws `ArgumentException`.
- The supported signature algorithms are RSA/SHA-256 (8), RSA/SHA-512 (10), ECDSA P-256/SHA-256 (13), ECDSA P-384/SHA-384 (14), Ed25519 (15) and Ed448 (16); the supported DS digests are SHA-1 (1), SHA-256 (2) and SHA-384 (4). The RSA keys have at most 4096 bits. The DS records with another algorithm or digest are ignored, and the SHA-1 ones too when the zone has a usable SHA-256 or SHA-384 one (RFC 4509 section 3). A zone with no usable DS record is treated as unsigned: it validates as [Insecure](cref:Meziantou.Framework.DnsClient.Response.DnssecValidationStatus.Insecure), with the issue [UnsupportedAlgorithm](cref:Meziantou.Framework.DnsClient.Response.DnssecValidationIssueCode.UnsupportedAlgorithm) or [UnsupportedDigest](cref:Meziantou.Framework.DnsClient.Response.DnssecValidationIssueCode.UnsupportedDigest) (RFC 6840 section 5.2).
- Signature validity periods are checked against [TimeProvider](cref:Meziantou.Framework.DnsClient.DnsClientOptions.TimeProvider), the system clock by default. A wrong clock makes valid signatures look expired or not yet valid.

### Trust anchors

[DnssecTrustAnchors](cref:Meziantou.Framework.DnsClient.DnssecTrustAnchors) defaults to [DnssecTrustAnchors.Root](cref:Meziantou.Framework.DnsClient.DnssecTrustAnchors.Root), the IANA root key digests that ship with the library. Replace the list to validate against your own anchors, for instance in a test environment with its own signed root; each [DnssecTrustAnchor](cref:Meziantou.Framework.DnsClient.DnssecTrustAnchor) is a DS record: a name, a key tag, an algorithm, a digest type and a digest. The root anchors change only when the root key is rolled over; update the package to get a new one.

An anchor can also name a zone below the root, such as an internal zone the root does not delegate. The closest anchor above a name applies: the client validates the keys of its zone with it, and does not query the zones above. Keep the root anchors in the list to validate the other names: a name that no anchor covers is [Indeterminate](cref:Meziantou.Framework.DnsClient.Response.DnssecValidationStatus.Indeterminate), with the issue [MissingDs](cref:Meziantou.Framework.DnsClient.Response.DnssecValidationIssueCode.MissingDs).
