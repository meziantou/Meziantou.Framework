# Meziantou.Framework.Pdf.TrustedLists

Reads the trusted lists of the European Union (ETSI TS 119 612) for the verification of the signatures of
[Meziantou.Framework.Pdf](https://www.nuget.org/packages/Meziantou.Framework.Pdf): the list of trusted lists and the
lists of the member states, their XAdES signatures checked against pinned certificates, and the trust services that
issued the certificates of the signers, with their status at the time of the signature and whether they are qualified.

## Usage

<!-- ref:../../tests/Meziantou.Framework.Pdf.TrustedLists.Tests/PdfTrustedListTests.cs;region=PdfTrustedLists_Verify;format=md-fenced-code-block;dedent=true -->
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

Download the EU trusted lists, and keep them until their next update:

<!-- ref:../../tests/Meziantou.Framework.Pdf.TrustedLists.Tests/PdfTrustedListTests.cs;region=PdfTrustedLists_OpenEu;format=md-fenced-code-block;dedent=true -->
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

The certificates that sign the list of trusted lists are published in the Official Journal of the European Union: the
application pins them, the package does not include them.
