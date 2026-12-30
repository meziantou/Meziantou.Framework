---
title: Trusted lists
description: Check that the signer of a document is certified by a trust service of the EU trusted lists (ETSI TS 119 612), and whether the service is qualified.
---

The member states of the European Union publish the trust services they supervise in trusted lists (ETSI TS 119 612), and the European Commission publishes the list of these lists (LOTL). A certificate issued by a qualified certificate authority of a trusted list supports a qualified electronic signature or seal. `Meziantou.Framework.Pdf` reads the signatures; `Meziantou.Framework.Pdf.TrustedLists` reads the trusted lists and checks their XAdES signatures:

```shell
dotnet add package Meziantou.Framework.Pdf.TrustedLists
```

The types are in the [Meziantou.Framework.Pdf.TrustedLists](cref:Meziantou.Framework.Pdf.TrustedLists) namespace.

## Verify a signature with a trusted list

A trusted list is an [IPdfTrustServiceProvider](cref:Meziantou.Framework.Pdf.Signing.IPdfTrustServiceProvider): add it to [TrustServiceProviders](cref:Meziantou.Framework.Pdf.Signing.PdfSignatureVerificationOptions.TrustServiceProviders), and [PdfSignatureVerifier](cref:Meziantou.Framework.Pdf.Signing.PdfSignatureVerifier) builds the chain of the signer to the certificates of its services:

<!-- ref:../../../tests/Meziantou.Framework.Pdf.TrustedLists.Tests/PdfTrustedListTests.cs;region=PdfTrustedLists_Verify;format=md-fenced-code-block;dedent=true -->
```csharp
// The list of a territory, its signature checked with a certificate the list of trusted lists gives for it
var trustedList = PdfTrustedLists.OpenSigned(listFile, [listSignerCertificate]);

// The services of the list are trust anchors: the chain of the signer is built to the authority that issued it
var verificationOptions = new PdfSignatureVerificationOptions();
verificationOptions.TrustServiceProviders.Add(trustedList);

// A document time stamp proves a date, not the agreement of a person: a document can have one without being signed
var signature = PdfSignatureVerifier.Verify(signedFile, options: null, verificationOptions).SingleOrDefault(item => !item.IsDocumentTimestamp);
var isQualified = signature is not null && signature.IsValid && signature.IsTrusted == true && signature.TrustService?.IsQualified == true;
```
<!-- endref -->

- [OpenSigned](cref:Meziantou.Framework.Pdf.TrustedLists.PdfTrustedLists.OpenSigned) checks the XAdES signature of the list with the certificates given, and throws `CryptographicException` when the list is not signed by one of them. [PdfTrustedList.Load](cref:Meziantou.Framework.Pdf.TrustedLists.PdfTrustedList.Load) reads a list without checking its signature, for a list the application checked before.
- The service of a certificate is the one that has the certificate of its issuer, or of an issuer of the chain the signature embeds. [TrustService](cref:Meziantou.Framework.Pdf.Signing.PdfSignatureInfo.TrustService) gives its type, its status at the validation time of the signature (from the history of the service), its name, its provider and its territory. The certificate of the issuer must identify the service at that time: after a change of keys, the keys of the history identify the service before the change only (the history of a list gives the key identifiers, usually without the certificates). The service is reported when the chain of the certificate is valid at that time up to it. The certificates of a service that is granted at that time are trust anchors: a service that was withdrawn before the signature is not trusted. A certificate of the list that cannot be read, or that has an extension that cannot be read, identifies no service.
- The type of the service must fit the certificate. The certificate of a signer is only certified by a certificate authority (`CA/QC`, `CA/PKC`...): a time stamp authority or a validation service that has the same key does not make a signer trusted. When a list declares the same authority several times, a service that qualifies the certificate is reported first, and services of the same type that disagree on the status do not qualify it.
- [IsQualified](cref:Meziantou.Framework.Pdf.Signing.PdfTrustServiceStatus.IsQualified) is `true` for a signer when the service is a qualified certificate authority (`CA/QC`) that was granted both at the validation time and when the certificate was issued, and whose qualifiers (`Qualifications` extensions, matched on the key usage and the policies of the certificate) do not mark the certificate as not qualified or as a certificate for seals or website authentication. For the certificate of a time stamp authority, it is `true` when the service is a granted qualified time stamp authority (`TSA/QTST`). [Qualifiers](cref:Meziantou.Framework.Pdf.Signing.PdfTrustServiceStatus.Qualifiers) gives the qualifiers that apply. A qualification whose criteria the library cannot evaluate (a criterion other than the key usages and the policies, or a certificate whose extension cannot be read) withholds the qualification. A criterion on the key usages does not match a certificate without the key usage extension.

## Download the EU trusted lists

[OpenEuAsync](cref:Meziantou.Framework.Pdf.TrustedLists.PdfTrustedLists.OpenEuAsync) downloads the list of trusted lists, checks its signature with pinned certificates, then downloads the list of each member state and checks it with the certificates the list of trusted lists gives for it:

<!-- ref:../../../tests/Meziantou.Framework.Pdf.TrustedLists.Tests/PdfTrustedListTests.cs;region=PdfTrustedLists_OpenEu;format=md-fenced-code-block;dedent=true -->
```csharp
// The certificates that sign the list of trusted lists are published in the Official Journal of the European Union
var options = new PdfTrustedListOptions { ListOfTrustedListsUri = new Uri("https://lists.example.com/eu-lotl.xml") };
options.ListOfTrustedListsSigningCertificateDigests.Add(pinnedDigest);
var trustedLists = await PdfTrustedLists.OpenEuAsync(httpClient, options, XunitCancellationToken);

// The lists are checked once, then saved: the application reads them back while they are up to date
using var cache = new MemoryStream();
trustedLists.Save(cache);
cache.Position = 0;
var cached = PdfTrustedListSet.Load(cache);
```
<!-- endref -->

- Pin the certificates that sign the list of trusted lists: [ListOfTrustedListsSigningCertificates](cref:Meziantou.Framework.Pdf.TrustedLists.PdfTrustedListOptions.ListOfTrustedListsSigningCertificates), or their SHA-256 digests in [ListOfTrustedListsSigningCertificateDigests](cref:Meziantou.Framework.Pdf.TrustedLists.PdfTrustedListOptions.ListOfTrustedListsSigningCertificateDigests) (hexadecimal, colons and spaces ignored). The European Commission publishes them in the Official Journal of the European Union, and they change: the library does not include them, and [OpenEuAsync](cref:Meziantou.Framework.Pdf.TrustedLists.PdfTrustedLists.OpenEuAsync) throws `ArgumentException` without them.
- The list of a member state that cannot be downloaded, whose signature is not valid, or that is out of date (past its next update, or closed) is not trusted, and is reported in [Failures](cref:Meziantou.Framework.Pdf.TrustedLists.PdfTrustedListSet.Failures); the other lists are read. A server that does not answer, that cuts its response or that never ends it fails only its own list: the `Timeout` of the `HttpClient` applies to each list, until its last byte. Up to four lists are downloaded at the same time. An out of date list of trusted lists throws `InvalidDataException`. [AllowExpiredLists](cref:Meziantou.Framework.Pdf.TrustedLists.PdfTrustedListOptions.AllowExpiredLists) reads them anyway. [Territories](cref:Meziantou.Framework.Pdf.TrustedLists.PdfTrustedListOptions.Territories) restricts the lists to download.
- A list larger than 64 MB, whose elements are nested more than 256 levels deep, or that has more than 1,000 attributes and namespace declarations on an element and the elements around it, throws `InvalidDataException`. So does a list whose elements repeat namespaces with more than 33,554,432 characters in total: the check of the signature writes the name of a namespace again on each element that uses it when its parent does not. The published lists are far below these limits.
- [PdfTrustedListSet](cref:Meziantou.Framework.Pdf.TrustedLists.PdfTrustedListSet) is a trust service provider for all the lists. [Save](cref:Meziantou.Framework.Pdf.TrustedLists.PdfTrustedListSet.Save) and [Load](cref:Meziantou.Framework.Pdf.TrustedLists.PdfTrustedListSet.Load) keep the lists that were checked, so that they are not downloaded for each verification: download them again before [NextUpdate](cref:Meziantou.Framework.Pdf.TrustedLists.PdfTrustedList.NextUpdate).

## Check the signature of a list

The signature of a list must be an enveloped XAdES signature of the whole list: one `ds:Signature` element, child of the root, with a reference to the document (enveloped signature and canonicalization transforms only) and a reference to its signed properties, whose signing certificate is the certificate of the signature. The certificate of the signature is a pinned certificate of the key information that verifies the signature: the key information can hold other certificates. A list with another signature, two signatures, a reference to another element, or two elements with the identifier a reference points to is refused. The signature uses RSA (PKCS #1 v1.5 or PSS) or ECDSA; another algorithm is refused, with a message that names it. The lists are read without DTD and without external entities, up to [MaxListSize](cref:Meziantou.Framework.Pdf.TrustedLists.PdfTrustedListOptions.MaxListSize).

The signature check uses `SignedXml`, which is not compatible with trimming and native AOT.
