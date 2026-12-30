---
title: Digital signatures
description: Sign a document with a certificate, a key outside the process or a remote signing service (PAdES B-B to B-LTA), certify it or lock fields, show the signature, verify the signatures, their trust and the changes made after them, and remove them.
---

A signature proves that the signed bytes of a document did not change since it was signed, and binds them to the certificate of the signer. The types are in the [Meziantou.Framework.Pdf.Signing](cref:Meziantou.Framework.Pdf.Signing) namespace.

## Sign a document

<!-- ref:../../../tests/Meziantou.Framework.Pdf.Tests/PdfSignerTests.cs;region=PdfSigning_Sign;format=md-fenced-code-block;dedent=true -->
```csharp
var document = new PdfDocument();
document.Pages.Add(PdfSize.A4).CreateContentBuilder()
    .DrawText("Contract", PdfFont.GetStandardFont(PdfStandardFont.Helvetica), 24, 60, 700);

// The certificate has its private key: X509CertificateLoader.LoadPkcs12FromFile loads one from a .pfx file
var signed = PdfSigner.Sign(document, new PdfSignatureOptions(certificate) { Reason = "I approve this contract" });

var signature = PdfSignatureVerifier.Verify(signed).Single();
var isValid = signature.IsValid && signature.CoversWholeDocument;
```
<!-- endref -->

- [PdfSigner.Sign](cref:Meziantou.Framework.Pdf.Signing.PdfSigner.Sign) returns the signed file. The signature is a PAdES baseline B-B signature (a CAdES detached signature, ETSI EN 319 142-1), in an invisible signature field on the first page.
- The signature is appended to the file as an incremental update, so the signatures the document already has stay valid. A document that was not read from a file is saved in full first; the changes made to a document read from a file are saved in the update of the signature.
- A file that is damaged in a way the bytes appended after the signature could exploit is saved in full first too, which invalidates the signatures it already has: a file whose cross-reference information was rebuilt, an object that is not at the offset of its cross-reference entry, or a stream whose `/Length` goes past the end of the file. A later update could add an object that the reader takes in place of the signed one, without changing its cross-reference entry.
- The certificate must have its private key (RSA or ECDSA): `X509CertificateLoader.LoadPkcs12FromFile` loads one from a `.pfx` file. A key the process does not hold (a cloud key management service, a hardware security module, a remote signing service) signs through an external signer or in two steps: see [Sign with a key outside the process](#sign-with-a-key-outside-the-process). Encrypted documents are signed with their keys.

| [PdfSignatureOptions](cref:Meziantou.Framework.Pdf.Signing.PdfSignatureOptions) | Default | Sets |
| --- | --- | --- |
| [Reason](cref:Meziantou.Framework.Pdf.Signing.PdfSignatureOptions.Reason), `Location`, [ContactInfo](cref:Meziantou.Framework.Pdf.Signing.PdfSignatureOptions.ContactInfo), [SignerName](cref:Meziantou.Framework.Pdf.Signing.PdfSignatureOptions.SignerName) | none | The information of the signature, shown by readers |
| [SigningTime](cref:Meziantou.Framework.Pdf.Signing.PdfSignatureOptions.SigningTime) | Now | The time the signer claims; only a time stamp proves it |
| [Certificates](cref:Meziantou.Framework.Pdf.Signing.PdfSignatureOptions.Certificates) | Empty | The other certificates of the chain of the signer, embedded so that the signature can be validated |
| [HashAlgorithm](cref:Meziantou.Framework.Pdf.Signing.PdfSignatureOptions.HashAlgorithm) | SHA-256 | The digest algorithm: SHA-256, SHA-384 or SHA-512 |
| [RsaSignaturePadding](cref:Meziantou.Framework.Pdf.Signing.PdfSignatureOptions.RsaSignaturePadding) | PKCS #1 v1.5 | `RSASignaturePadding.Pss` for an RSASSA-PSS signature (RSA keys only) |
| [FieldName](cref:Meziantou.Framework.Pdf.Signing.PdfSignatureOptions.FieldName) | `Signature1`, `Signature2`... | The name of the signature field. An existing signature field that is not signed yet is signed; the name of any other field throws `ArgumentException` |
| [Appearance](cref:Meziantou.Framework.Pdf.Signing.PdfSignatureOptions.Appearance) | Invisible | The page and the rectangle of a visible signature, and its drawing or the options of the default layout |
| [Certification](cref:Meziantou.Framework.Pdf.Signing.PdfSignatureOptions.Certification), [FieldLock](cref:Meziantou.Framework.Pdf.Signing.PdfSignatureOptions.FieldLock) | none | The changes a certification signature allows, and the fields the signature locks |
| [TimestampAuthority](cref:Meziantou.Framework.Pdf.Signing.PdfSignatureOptions.TimestampAuthority), [HttpClient](cref:Meziantou.Framework.Pdf.Signing.PdfSignatureOptions.HttpClient) | none | The time stamp authority of a B-T signature, and the client to call it |
| [FallbackTimestampAuthorities](cref:Meziantou.Framework.Pdf.Signing.PdfSignatureOptions.FallbackTimestampAuthorities), [ContinueWithoutTimestamp](cref:Meziantou.Framework.Pdf.Signing.PdfSignatureOptions.ContinueWithoutTimestamp) | none, `false` | The authorities asked when the previous ones fail, and whether to sign without time stamp when all fail |
| [ReservedSize](cref:Meziantou.Framework.Pdf.Signing.PdfSignatureOptions.ReservedSize) | Computed | The bytes reserved for the signature in the file |

## Time stamp a signature

A time stamp from a trusted authority (RFC 3161) proves when the document was signed (PAdES B-T). It needs a request to the authority, so it is done by [SignAsync](cref:Meziantou.Framework.Pdf.Signing.PdfSigner.SignAsync); [Sign](cref:Meziantou.Framework.Pdf.Signing.PdfSigner.Sign) throws `ArgumentException` when a time stamp is asked:

<!-- ref:../../../tests/Meziantou.Framework.Pdf.Tests/PdfSignerTests.cs;region=PdfSigning_Timestamp;format=md-fenced-code-block;dedent=true -->
```csharp
// PAdES B-T: the signature is stamped by an RFC 3161 time stamp authority
var options = new PdfSignatureOptions(certificate)
{
    TimestampAuthority = new Uri("http://timestamp.example.com/"),
    HttpClient = httpClient,
};
var signed = await PdfSigner.SignAsync(document, options, XunitCancellationToken);
```
<!-- endref -->

[SignAsync](cref:Meziantou.Framework.Pdf.Signing.PdfSigner.SignAsync) throws `HttpRequestException` when the authority cannot be reached.

### Several time stamp authorities

A time stamp authority can be down. [FallbackTimestampAuthorities](cref:Meziantou.Framework.Pdf.Signing.PdfSignatureOptions.FallbackTimestampAuthorities) lists the authorities asked, in order, when the previous one cannot be reached, answers with an error, times out or gives a response that is not valid. With [ContinueWithoutTimestamp](cref:Meziantou.Framework.Pdf.Signing.PdfSignatureOptions.ContinueWithoutTimestamp), the document is signed without time stamp (PAdES B-B) when none answers. [SignWithResultAsync](cref:Meziantou.Framework.Pdf.Signing.PdfSigner.SignWithResultAsync) tells which authority stamped the signature and why the others failed:

<!-- ref:../../../tests/Meziantou.Framework.Pdf.Tests/PdfSignerTests.cs;region=PdfSigning_TimestampFailover;format=md-fenced-code-block;dedent=true -->
```csharp
// The authorities are asked in order; when none answers, the signature is made without time stamp (PAdES B-B)
var options = new PdfSignatureOptions(certificate)
{
    TimestampAuthority = new Uri("http://timestamp1.example.com/"),
    FallbackTimestampAuthorities = { new Uri("http://timestamp2.example.com/") },
    ContinueWithoutTimestamp = true,
    HttpClient = httpClient,
};
var result = await PdfSigner.SignWithResultAsync(document, options, XunitCancellationToken);

// TimestampAuthority is the authority that stamped the signature, TimestampFailures the errors of the others
var isTimestamped = result.IsTimestamped;
var signed = result.File;
```
<!-- endref -->

- Without [ContinueWithoutTimestamp](cref:Meziantou.Framework.Pdf.Signing.PdfSignatureOptions.ContinueWithoutTimestamp), the signature fails when no authority answers: with the exception of the authority when there is one, or an `AggregateException` of the errors of each.
- A signature without time stamp can be time stamped later by a document time stamp (see [Long-term validation](#long-term-validation)), which makes it B-T.
- [PdfTimestampOptions](cref:Meziantou.Framework.Pdf.Signing.PdfTimestampOptions) has the same options for the document time stamps; [TimestampWithResultAsync](cref:Meziantou.Framework.Pdf.Signing.PdfSigner.TimestampWithResultAsync) returns the file without document time stamp when none answers and [ContinueWithoutTimestamp](cref:Meziantou.Framework.Pdf.Signing.PdfTimestampOptions.ContinueWithoutTimestamp) is set.

## Sign with a key outside the process

The private key of a signer is often in a cloud key management service, a hardware security module or a remote signing service. Give the certificate of the signer, without its private key, and an [PdfExternalSigner](cref:Meziantou.Framework.Pdf.Signing.PdfExternalSigner) that computes the signature value:

<!-- ref:../../../tests/Meziantou.Framework.Pdf.Tests/PdfSignerTests.cs;region=PdfSigning_ExternalSigner;format=md-fenced-code-block;dedent=true -->
```csharp
// The private key stays in a key management service: the library gives the digest to sign, the service returns the signature value
var externalSigner = PdfExternalSigner.Create((request, cancellationToken) =>
{
    // Such as the Sign operation of a cloud key management service, with request.Hash and request.SignatureAlgorithm
    var signatureValue = key.SignHash(request.Hash.ToArray(), request.HashAlgorithm, request.RsaSignaturePadding!);
    return ValueTask.FromResult(signatureValue);
});

// The certificate has no private key
var options = new PdfSignatureOptions(certificate, externalSigner) { Reason = "I approve this contract" };
var signed = await PdfSigner.SignAsync(document, options, XunitCancellationToken);
```
<!-- endref -->

- The signer receives a [PdfSignatureRequest](cref:Meziantou.Framework.Pdf.Signing.PdfSignatureRequest): the data to sign ([Data](cref:Meziantou.Framework.Pdf.Signing.PdfSignatureRequest.Data), the signed attributes of the CMS signature), its digest ([Hash](cref:Meziantou.Framework.Pdf.Signing.PdfSignatureRequest.Hash)), the digest algorithm and the [SignatureAlgorithm](cref:Meziantou.Framework.Pdf.Signing.PdfSignatureRequest.SignatureAlgorithm): RSA with PKCS #1 v1.5 padding, RSA with PSS padding ([RsaSignaturePadding](cref:Meziantou.Framework.Pdf.Signing.PdfSignatureOptions.RsaSignaturePadding) set to `RSASignaturePadding.Pss`: MGF1 with the digest algorithm and a salt of the length of the digest), or ECDSA. Sign the data for a service that hashes it, or the digest for a service that signs a digest: the hash is the bare digest, not a PKCS #1 `DigestInfo`.
- An ECDSA signature value can be in the IEEE P1363 format (`r` and `s` concatenated, as `ECDsa.SignHash` and most key vaults return it) or DER encoded: the library converts it to the DER encoding CMS needs.
- The library checks the signature value with the public key of the certificate before it writes it, and throws a `CryptographicException` when it is not valid (a wrong key, padding or digest), instead of writing an invalid signature.
- `Sign` calls the external signer synchronously: use `SignAsync` when it does I/O.

### Sign with a remote signing service (CSC)

[PdfCscSigner](cref:Meziantou.Framework.Pdf.Signing.PdfCscSigner) is an external signer for the remote signing services that implement the API v2 of the Cloud Signature Consortium (CSC): the service holds the key of a credential and signs the digests the library gives it. [CreateAsync](cref:Meziantou.Framework.Pdf.Signing.PdfCscSigner.CreateAsync) reads the certificates of the credential (`credentials/info`), and each signature authorizes the credential (`credentials/authorize`) then signs the digest (`signatures/signHash`):

<!-- ref:../../../tests/Meziantou.Framework.Pdf.Tests/PdfSignerTests.cs;region=PdfSigning_Csc;format=md-fenced-code-block;dedent=true -->
```csharp
// The authorization factors the user entered, such as a PIN and a one-time password
var factors = new Dictionary<string, string>(StringComparer.Ordinal) { ["PIN"] = "123456", ["OTP"] = "424242" };

// A credential of a remote signing service (Cloud Signature Consortium API v2): the service holds the key
var authorization = new PdfCscAuthorization
{
    AccessToken = "access-token", // the OAuth 2.0 access token the application got from the service
    AuthorizationDataProvider = (request, cancellationToken) =>
    {
        // The credential asks for the authorization factors its objects describe
        IReadOnlyDictionary<string, string> values = request.Objects.ToDictionary(item => item.Id, item => factors[item.Id], StringComparer.Ordinal);
        return ValueTask.FromResult(values);
    },
};
var signer = await PdfCscSigner.CreateAsync(httpClient, new Uri("https://signing.example.com/csc/v2/"), "credential-1", authorization, XunitCancellationToken);

var options = new PdfSignatureOptions(signer.Certificate, signer) { Reason = "I approve this contract" };
options.Certificates.AddRange(signer.Chain);
var signed = await PdfSigner.SignAsync(document, options, XunitCancellationToken);
```
<!-- endref -->

- [PdfCscAuthorization](cref:Meziantou.Framework.Pdf.Signing.PdfCscAuthorization) gives the OAuth 2.0 access token of the service ([AccessToken](cref:Meziantou.Framework.Pdf.Signing.PdfCscAuthorization.AccessToken), or [AccessTokenProvider](cref:Meziantou.Framework.Pdf.Signing.PdfCscAuthorization.AccessTokenProvider) to get a fresh one for each request). The application gets the token: the library does not run the OAuth flows.
- A credential with the `explicit` authorization mode asks for authorization factors, such as a PIN or a one-time password: [AuthorizationObjects](cref:Meziantou.Framework.Pdf.Signing.PdfCscSigner.AuthorizationObjects) and [AuthorizationExpression](cref:Meziantou.Framework.Pdf.Signing.PdfCscSigner.AuthorizationExpression) describe them, and [AuthorizationDataProvider](cref:Meziantou.Framework.Pdf.Signing.PdfCscAuthorization.AuthorizationDataProvider) returns their values for the digest to sign. A credential in the `implicit` mode is authorized without them.
- [SignatureActivationDataProvider](cref:Meziantou.Framework.Pdf.Signing.PdfCscAuthorization.SignatureActivationDataProvider) gives the signature activation data (SAD) the application got itself, for instance with an OAuth 2.0 flow for the `credential` scope: the credential is then not authorized again. A credential in the `oauth2code` mode is authorized by the access token.
- The signature algorithm is RSA (PKCS #1 v1.5 or PSS, from [RsaSignaturePadding](cref:Meziantou.Framework.Pdf.Signing.PdfSignatureOptions.RsaSignaturePadding)) or ECDSA, from the key of the certificate. A service error throws an `HttpRequestException` with the error the service returns, a service that cuts its response or does not end it before the timeout of the client throws an `HttpRequestException` too, and an `InvalidOperationException` when the key of the credential is disabled.

### Sign in two steps

When the signature value comes later, or from another process (a signing service that asks the signer for an approval), [PdfSigner.PrepareSignature](cref:Meziantou.Framework.Pdf.Signing.PdfSigner.PrepareSignature) writes the file with the space reserved for the signature and returns the data to sign; [PdfSigner.CompleteSignatureAsync](cref:Meziantou.Framework.Pdf.Signing.PdfSigner.CompleteSignatureAsync) writes the signature value, with the time stamp when the options of the preparation give a time stamp authority:

<!-- ref:../../../tests/Meziantou.Framework.Pdf.Tests/PdfSignerTests.cs;region=PdfSigning_PrepareAndComplete;format=md-fenced-code-block;dedent=true -->
```csharp
// 1. Prepare the file and the data to sign, and keep the state until the signature value comes back
var prepared = PdfSigner.PrepareSignature(document, new PdfSignatureOptions(certificate)
{
    TimestampAuthority = new Uri("http://timestamp.example.com/"),
});
var hashToSign = prepared.Request.Hash.ToArray();
var state = prepared.Export();

// 2. The signing service signs the digest, possibly after the approval of the signer
var signatureValue = key.SignHash(hashToSign);

// 3. Complete the signature, later or in another process: the time stamp is requested now
var restored = PdfPreparedSignature.Import(state);
var result = await PdfSigner.CompleteSignatureAsync(restored, signatureValue, httpClient, XunitCancellationToken);
var signed = result.File;
```
<!-- endref -->

- [Export](cref:Meziantou.Framework.Pdf.Signing.PdfPreparedSignature.Export) gives the state of the prepared signature (the file, the certificates, the algorithms and the time stamp authorities) as bytes to store until the signature value comes back, and [Import](cref:Meziantou.Framework.Pdf.Signing.PdfPreparedSignature.Import) reads them back. The `HttpClient` of the options is not part of the state: pass one to [CompleteSignatureAsync](cref:Meziantou.Framework.Pdf.Signing.PdfSigner.CompleteSignatureAsync).
- The time stamp is requested when the signature is completed: it stamps the signature value, which does not exist before.
- [CompleteSignature](cref:Meziantou.Framework.Pdf.Signing.PdfSigner.CompleteSignature) completes a signature without time stamp synchronously. A prepared signature can be completed again, for instance after a signature value that was not valid.

## Show the signature on a page

By default the signature field is invisible. Set [Appearance](cref:Meziantou.Framework.Pdf.Signing.PdfSignatureOptions.Appearance) to show it in a rectangle of a page, given in the default user space of the page (points, from the bottom left of the page). The widget is printed with the page, and readers show it in the list of annotations of the page.

Without a drawing, the library draws a default layout: the name of the signer ([SignerName](cref:Meziantou.Framework.Pdf.Signing.PdfSignatureOptions.SignerName), or the name of the certificate), the date ([SigningTime](cref:Meziantou.Framework.Pdf.Signing.PdfSignatureOptions.SigningTime), as `yyyy-MM-dd HH:mm:ss` and its offset), the reason and the location, with an optional image, such as a scan of a handwritten signature or a logo:

<!-- ref:../../../tests/Meziantou.Framework.Pdf.Tests/PdfSignerTests.cs;region=PdfSigning_DefaultAppearance;format=md-fenced-code-block;dedent=true -->
```csharp
// Without a drawing, the library draws the name of the signer, the date, the reason and the location, and the image at their left
var options = new PdfSignatureOptions(certificate)
{
    Reason = "I approve this contract",
    Location = "Paris",
    SigningTime = new DateTimeOffset(2026, 1, 2, 3, 4, 5, TimeSpan.Zero),
    Appearance = new PdfSignatureAppearance(pageIndex: 0, PdfRectangle.FromSize(60, 60, 200, 50))
    {
        Image = image, // Such as PdfImage.Load("signature.png")
    },
};
var signed = PdfSigner.Sign(document, options);
```
<!-- endref -->

| [PdfSignatureAppearance](cref:Meziantou.Framework.Pdf.Signing.PdfSignatureAppearance) | Default | Sets |
| --- | --- | --- |
| [Image](cref:Meziantou.Framework.Pdf.Signing.PdfSignatureAppearance.Image) | none | The image, scaled to fit the left 40% of the rectangle (the top 40% when the rectangle is taller than wide), keeping its proportions |
| [Font](cref:Meziantou.Framework.Pdf.Signing.PdfSignatureAppearance.Font) | Helvetica | The font of the text. Helvetica shows the characters of `WinAnsiEncoding`: use an embedded font ([PdfFont.Load](cref:Meziantou.Framework.Pdf.PdfFont.Load)) for the others, or [Sign](cref:Meziantou.Framework.Pdf.Signing.PdfSigner.Sign) throws `ArgumentException` |
| [FontSize](cref:Meziantou.Framework.Pdf.Signing.PdfSignatureAppearance.FontSize) | Fitted | The font size; by default the largest size, up to 10, at which the text fits in the rectangle |

To draw the appearance yourself, set [Draw](cref:Meziantou.Framework.Pdf.Signing.PdfSignatureAppearance.Draw): it receives the content builder of the appearance, whose coordinates are those of the rectangle, from (0, 0) at its bottom left. A drawing that draws nothing gives an empty appearance.

<!-- ref:../../../tests/Meziantou.Framework.Pdf.Tests/PdfSignerTests.cs;region=PdfSigning_VisibleSignature;format=md-fenced-code-block;dedent=true -->
```csharp
// The widget is shown on the first page, at the bottom left; the drawing is in the coordinates of the rectangle
var options = new PdfSignatureOptions(certificate)
{
    Reason = "I approve this contract",
    Appearance = new PdfSignatureAppearance(pageIndex: 0, PdfRectangle.FromSize(60, 60, 200, 50))
    {
        Draw = builder => builder
            .DrawText("Signed by Alice", PdfFont.GetStandardFont(PdfStandardFont.Helvetica), 12, 8, 30)
            .DrawText("I approve this contract", PdfFont.GetStandardFont(PdfStandardFont.Helvetica), 9, 8, 12),
    },
};
var signed = PdfSigner.Sign(document, options);
```
<!-- endref -->

## Certify a document or lock fields

A certification signature is the first signature of a document: [Certification](cref:Meziantou.Framework.Pdf.Signing.PdfSignatureOptions.Certification) sets the changes it allows after it (DocMDP). [PdfCertificationLevel.NoChanges](cref:Meziantou.Framework.Pdf.Signing.PdfCertificationLevel.NoChanges) forbids any other signature, [FormFilling](cref:Meziantou.Framework.Pdf.Signing.PdfCertificationLevel.FormFilling) allows filling in the form and signing, and [FormFillingAndAnnotations](cref:Meziantou.Framework.Pdf.Signing.PdfCertificationLevel.FormFillingAndAnnotations) also allows annotations. Validation data and document time stamps are allowed at every level. [Sign](cref:Meziantou.Framework.Pdf.Signing.PdfSigner.Sign) throws `InvalidOperationException` when the certification of the document does not allow another signature, or when a certification is requested for a document that is already signed.

[FieldLock](cref:Meziantou.Framework.Pdf.Signing.PdfSignatureOptions.FieldLock) locks fields (FieldMDP): `new PdfFieldLock(PdfFieldLockAction.Include, ["Name"])` locks the field `Name` and its descendants; [PdfFieldLockAction.All](cref:Meziantou.Framework.Pdf.Signing.PdfFieldLockAction.All) locks every field. When a signature field that is not signed yet has a lock dictionary, its lock is used.

## Long-term validation

A signature can be validated years later only with the certificates and the revocation evidence of the time it was made. [PdfSigner.AddValidationData](cref:Meziantou.Framework.Pdf.Signing.PdfSigner.AddValidationData) writes them to the document security store (PAdES B-LT), with the certificates the signatures and their time stamps embed; [PdfSigner.TimestampAsync](cref:Meziantou.Framework.Pdf.Signing.PdfSigner.TimestampAsync) then adds a document time stamp that protects them (PAdES B-LTA). Repeat both steps before the time stamp authority's certificate expires to extend the validity.

<!-- ref:../../../tests/Meziantou.Framework.Pdf.Tests/PdfSignerTests.cs;region=PdfSigning_LongTermValidation;format=md-fenced-code-block;dedent=true -->
```csharp
// PAdES B-LT: the certificates and the revocation evidence that validate the signatures, in the document security store
var validationData = new PdfValidationData();
validationData.Certificates.Add(authority.Certificate);
validationData.CertificateRevocationLists.Add(CertificateRevocationList);
var withValidationData = PdfSigner.AddValidationData(PdfDocument.Open(signedFile), validationData);

// PAdES B-LTA: a document time stamp protects the validation data
var timestamped = await PdfSigner.TimestampAsync(PdfDocument.Open(withValidationData), new PdfTimestampOptions(new Uri("http://timestamp.example.com/"))
{
    HttpClient = httpClient,
}, XunitCancellationToken);
```
<!-- endref -->

- The data the store already has is not added again. This method writes no VRI dictionaries.

[PdfSigner.AddValidationDataAsync](cref:Meziantou.Framework.Pdf.Signing.PdfSigner.AddValidationDataAsync) gathers the validation data itself: it builds the chains of the signers, of the time stamp authorities and of the document time stamps from the certificates the signatures embed, those of the store and those of [PdfValidationDataOptions](cref:Meziantou.Framework.Pdf.Signing.PdfValidationDataOptions), and finds the revocation evidence of each certificate of the chains that is not self-signed among the revocation lists and the OCSP responses of the options and of the store. With [DownloadMissingData](cref:Meziantou.Framework.Pdf.Signing.PdfValidationDataOptions.DownloadMissingData), it downloads what is missing with the HTTP client of the options: the issuers from the addresses of the certificates (`caIssuers`), then an OCSP response from the responder of each certificate, or else the revocation list of one of its distribution points. [IncludeVri](cref:Meziantou.Framework.Pdf.Signing.PdfValidationDataOptions.IncludeVri) adds a VRI dictionary for each signature, which lists the certificates and the revocation evidence of its chains.

<!-- ref:../../../tests/Meziantou.Framework.Pdf.Tests/PdfSignerTests.cs;region=PdfSigning_DownloadValidationData;format=md-fenced-code-block;dedent=true -->
```csharp
// PAdES B-LT: the chains of the signatures are completed, and the missing revocation evidence is downloaded
// from the addresses of the certificates (OCSP responders, revocation lists, issuers)
var options = new PdfValidationDataOptions
{
    DownloadMissingData = true,
    HttpClient = httpClient,
    IncludeVri = true,
};
options.Certificates.Add(trustedRoot);
var withValidationData = await PdfSigner.AddValidationDataAsync(PdfDocument.Open(signedFile), options, XunitCancellationToken);
```
<!-- endref -->

- Nothing is downloaded unless [DownloadMissingData](cref:Meziantou.Framework.Pdf.Signing.PdfValidationDataOptions.DownloadMissingData) is set; [AddValidationData](cref:Meziantou.Framework.Pdf.Signing.PdfSigner.AddValidationData) with [PdfValidationDataOptions](cref:Meziantou.Framework.Pdf.Signing.PdfValidationDataOptions) does the same work offline. Pass an `HttpClient` configured with the proxy and the timeouts of the application.
- The addresses come from the certificates of the signatures, so the author of the document chooses them. A server that handles documents it does not trust must pass an `HttpClient` that cannot reach the internal addresses of its network. At most 10 addresses of each kind are tried for a certificate. The size of a response is limited: [MaxCertificateRevocationListSize](cref:Meziantou.Framework.Pdf.Signing.PdfValidationDataOptions.MaxCertificateRevocationListSize) for a revocation list (64 MiB by default), and 1 MiB for an OCSP response or an issuer.
- An address that answers with an error, does not end its response before the timeout of the client, cuts it or exceeds the limit is a failure: the next address is tried.
- The evidence the document has is not downloaded again when it gives the status of the certificate at the time of the signature: the time of its time stamp, else of the first document time stamp after it, else the current time. Evidence that is too old for a signature, such as the revocation list of an earlier signature, is completed with new evidence. A certificate that expired before that time needs no newer evidence, because its authority no longer has to give its status.
- Give the root certificates in [Certificates](cref:Meziantou.Framework.Pdf.Signing.PdfValidationDataOptions.Certificates): the chains end where no issuer is found.
- The library does not check the downloaded data: a revocation list or an OCSP response is stored when it comes from the issuer of the certificate, whatever its status. Validate the signatures with the trust policy of the application. When no address of a certificate gives the missing evidence, the method throws an `HttpRequestException`.
- The revocation evidence of the certificates of the OCSP responders is not downloaded: they usually have the `id-pkix-ocsp-nocheck` extension (RFC 6960, 4.2.2.2.1).
- [PdfSignatureVerifier.GetValidationData](cref:Meziantou.Framework.Pdf.Signing.PdfSignatureVerifier.GetValidationData) reads the store back, for instance to build the chains offline with `X509ChainPolicy.ExtraStore`.

## Verify the signatures

[PdfSignatureVerifier.Verify](cref:Meziantou.Framework.Pdf.Signing.PdfSignatureVerifier.Verify) finds the signatures of a file and checks each of them: the bytes it covers are those that were signed, the cryptographic signature matches the certificate it embeds, and its time stamp is valid. Without verification options, it does not decide whether the signer is trusted: check the trust with [PdfSignatureVerificationOptions](cref:Meziantou.Framework.Pdf.Signing.PdfSignatureVerificationOptions) ([Check the trust](#check-the-trust)), or build the chain of the certificate with the policy of the application. Pass [PdfReadOptions](cref:Meziantou.Framework.Pdf.PdfReadOptions) with the password to verify an encrypted document.

<!-- ref:../../../tests/Meziantou.Framework.Pdf.Tests/PdfSignerTests.cs;region=PdfSigning_Verify;format=md-fenced-code-block;dedent=true -->
```csharp
public static bool IsSignedByTrustedSigner(byte[] file, X509Certificate2 trustedRoot)
{
    foreach (var signature in PdfSignatureVerifier.Verify(file))
    {
        // A document time stamp proves a date, not the agreement of a person
        if (signature.IsDocumentTimestamp)
            continue;

        // Intact and cryptographically valid, and nothing was appended to the file after it
        if (!signature.IsValid || !signature.CoversWholeDocument || signature.Certificate is null)
            continue;

        // The library does not decide whether the signer is trusted: the application builds the chain
        using var chain = new X509Chain();
        chain.ChainPolicy.TrustMode = X509ChainTrustMode.CustomRootTrust;
        chain.ChainPolicy.CustomTrustStore.Add(trustedRoot);
        chain.ChainPolicy.ExtraStore.AddRange(signature.Certificates);
        chain.ChainPolicy.RevocationMode = X509RevocationMode.NoCheck; // a private root without revocation lists
        if (chain.Build(signature.Certificate))
            return true;
    }

    return false;
}
```
<!-- endref -->

| [PdfSignatureInfo](cref:Meziantou.Framework.Pdf.Signing.PdfSignatureInfo) | Tells |
| --- | --- |
| [IsValid](cref:Meziantou.Framework.Pdf.Signing.PdfSignatureInfo.IsValid) | The signature is intact, cryptographically valid, its time stamps are valid, its ESS signing certificate names the certificate of the signer, and no change after it breaks its certification or its field lock |
| [IsDocumentIntact](cref:Meziantou.Framework.Pdf.Signing.PdfSignatureInfo.IsDocumentIntact), [IsSignatureValid](cref:Meziantou.Framework.Pdf.Signing.PdfSignatureInfo.IsSignatureValid), [IsTimestampValid](cref:Meziantou.Framework.Pdf.Signing.PdfSignatureInfo.IsTimestampValid), [IsSigningCertificateValid](cref:Meziantou.Framework.Pdf.Signing.PdfSignatureInfo.IsSigningCertificateValid) | Each of these checks; [IsTimestampValid](cref:Meziantou.Framework.Pdf.Signing.PdfSignatureInfo.IsTimestampValid) is `null` without a time stamp, and `false` when any of several time stamps is invalid; [IsSigningCertificateValid](cref:Meziantou.Framework.Pdf.Signing.PdfSignatureInfo.IsSigningCertificateValid) is `null` without the attribute, except for `ETSI.CAdES.detached`, which requires it |
| [Modifications](cref:Meziantou.Framework.Pdf.Signing.PdfSignatureInfo.Modifications), [AreModificationsPermitted](cref:Meziantou.Framework.Pdf.Signing.PdfSignatureInfo.AreModificationsPermitted) | The objects the revisions appended after the signature added or changed, with what each change is (a signature, validation data, a document time stamp, form filling, an annotation, or another change; the content of the pages is always another change, even when an annotation uses it), and whether the certification and the field lock of the signature allow them. The changes made after a signature that is not intact or not cryptographically valid are not compared: there are no modifications, and they are not permitted |
| [CertificationLevel](cref:Meziantou.Framework.Pdf.Signing.PdfSignatureInfo.CertificationLevel), [FieldLock](cref:Meziantou.Framework.Pdf.Signing.PdfSignatureInfo.FieldLock) | The certification and the field lock of the signature |
| [CoversWholeDocument](cref:Meziantou.Framework.Pdf.Signing.PdfSignatureInfo.CoversWholeDocument) | Nothing was appended to the file after the signature. When it is `false`, the document was changed after it was signed: the signature covers an earlier revision only |
| [Certificate](cref:Meziantou.Framework.Pdf.Signing.PdfSignatureInfo.Certificate), [Certificates](cref:Meziantou.Framework.Pdf.Signing.PdfSignatureInfo.Certificates) | The certificate of the signer, and the certificates the signature embeds |
| [SigningTime](cref:Meziantou.Framework.Pdf.Signing.PdfSignatureInfo.SigningTime), [TimestampTime](cref:Meziantou.Framework.Pdf.Signing.PdfSignatureInfo.TimestampTime) | The time the signer claims, and the time a time stamp proves |
| [Reason](cref:Meziantou.Framework.Pdf.Signing.PdfSignatureInfo.Reason), `Location`, [ContactInfo](cref:Meziantou.Framework.Pdf.Signing.PdfSignatureInfo.ContactInfo), [SignerName](cref:Meziantou.Framework.Pdf.Signing.PdfSignatureInfo.SignerName), [FieldName](cref:Meziantou.Framework.Pdf.Signing.PdfSignatureInfo.FieldName) | The information of the signature |
| [SubFilter](cref:Meziantou.Framework.Pdf.Signing.PdfSignatureInfo.SubFilter), [IsDocumentTimestamp](cref:Meziantou.Framework.Pdf.Signing.PdfSignatureInfo.IsDocumentTimestamp) | The format: `ETSI.CAdES.detached`, `adbe.pkcs7.detached`, `adbe.pkcs7.sha1`, or `ETSI.RFC3161` for a document time stamp, which is not the signature of a person (see [Tell the signatures from the document time stamps](#tell-the-signatures-from-the-document-time-stamps)) |
| [Level](cref:Meziantou.Framework.Pdf.Signing.PdfSignatureInfo.Level) | The PAdES baseline level the signature reaches: B-B, B-T, B-LT, B-LTA, or `None` for the other formats, the document time stamps and the signatures that are not valid |
| [WeakAlgorithms](cref:Meziantou.Framework.Pdf.Signing.PdfSignatureInfo.WeakAlgorithms), [HasWeakAlgorithms](cref:Meziantou.Framework.Pdf.Signing.PdfSignatureInfo.HasWeakAlgorithms) | The weak algorithms of the signature and of its time stamps: MD5 and SHA-1 digests, in what is signed or in the signature of a time stamp, RSA keys of fewer than 2048 bits, elliptic curve keys of fewer than 256 bits |
| [IsTrusted](cref:Meziantou.Framework.Pdf.Signing.PdfSignatureInfo.IsTrusted), [ChainStatus](cref:Meziantou.Framework.Pdf.Signing.PdfSignatureInfo.ChainStatus), [RevocationStatus](cref:Meziantou.Framework.Pdf.Signing.PdfSignatureInfo.RevocationStatus), [IsTimestampTrusted](cref:Meziantou.Framework.Pdf.Signing.PdfSignatureInfo.IsTimestampTrusted), [ValidationTime](cref:Meziantou.Framework.Pdf.Signing.PdfSignatureInfo.ValidationTime) | The trust of the signer and of the time stamp authority, with [PdfSignatureVerificationOptions](cref:Meziantou.Framework.Pdf.Signing.PdfSignatureVerificationOptions) only (see [Check the trust](#check-the-trust)) |
| [Error](cref:Meziantou.Framework.Pdf.Signing.PdfSignatureInfo.Error) | Why the signature could not be checked |

- The information of a signature (the name of the signer, the reason, the time and the format) is read from the revision it signs: a later change of the signature dictionary is reported in [Modifications](cref:Meziantou.Framework.Pdf.Signing.PdfSignatureInfo.Modifications), not returned as the information. The information of a signature that is not intact or not cryptographically valid is the one of the current document. [FieldName](cref:Meziantou.Framework.Pdf.Signing.PdfSignatureInfo.FieldName) is always the name of the field in the current document.
- A signature has one signer: CMS signed data with more signers has an [Error](cref:Meziantou.Framework.Pdf.Signing.PdfSignatureInfo.Error). So does a signature in a detached format whose CMS signed data embeds a content.
- At most 500 revisions are compared with the document: beyond, a signature that does not cover the whole document has an [Error](cref:Meziantou.Framework.Pdf.Signing.PdfSignatureInfo.Error).
- [Modifications](cref:Meziantou.Framework.Pdf.Signing.PdfSignatureInfo.Modifications) is a summary built from the structure of the document (the fields, the annotations of the pages, the document security store), not a proof that the pages look the same: review it, and treat a [PdfModificationKind.Other](cref:Meziantou.Framework.Pdf.Signing.PdfModificationKind.Other) change as a change of the content.
- Validation data is what the document security store lists: its `Certs`, `OCSPs` and `CRLs` arrays, its VRI dictionaries, and the streams they reference. An annotation of a page is an annotation, even when the store or a signature references it, and a document time stamp whose widget shows or prints an appearance, or has an action, is a signature: a certification that forbids changes does not allow them.
- A field keeps the name it had when the document was signed: a field that is renamed, that changes its type or its parent, or that is removed from the form is another change, and the field lock applies to its signed name. A field that the form did not have when the document was signed is a new field, another change, even when the signed revision had its object (a field that no page and no form referenced, or that the form referenced with another generation): adding it is not the filling of a form.
- A signature field that is added must be signed, or show nothing: an added signature field without a signature whose widget shows an appearance is an [Other](cref:Meziantou.Framework.Pdf.Signing.PdfModificationKind.Other) change, which no certification allows, as its appearance can cover the content of the page. The signature must be the one of the field: the revision it covers must have the field, with the same entries. A new field, or an existing signature field, that refers to the signature of another field is an [Other](cref:Meziantou.Framework.Pdf.Signing.PdfModificationKind.Other) change too.
- Filling a field changes its value and what its widgets show for it (`V`, `RV`, `I`, `TI`, `AP`, `AS`, `DA`, `DS`, `Q`, `M` and `MK`), in the field or in the objects these entries reference. A change of its other entries (its rectangle, its flags, its actions, its default value...) is another change, and so is a widget that is added to a page or removed from it. Signing an existing signature field can also change its lock and the flags of its widget.
- The field lock applies to everything a locked field uses: its dictionary, its widgets, the objects their entries reference, and the entries it inherits from its parents. An object that several fields use, such as a font, is locked when one of them is.
- An object whose cross-reference entry is the same in the signed revision and in the current document is compared by value when the signed revision does not have it at the offset of its entry or in the object stream of its entry, or when its bytes reach the end of the revision (a stream whose `/Length` goes past it, or ends so close to it that the `endstream` keyword is cut): the bytes an update appends can change such an object without a new cross-reference entry.
- The trailer of the file is compared too: an update whose trailer gives another catalog (`/Root`), another encryption (`/Encrypt`) or another first part of the file identifier (`/ID`, from which the keys of an encrypted file are computed) is reported as a [PdfModificationKind.Other](cref:Meziantou.Framework.Pdf.Signing.PdfModificationKind.Other) change of the object 0. The second part of the identifier changes with each update, and an update may add an identifier to a file that is not encrypted.
- An object of the signed revision that an update redefines with another generation is reported as removed: the references to the signed object resolve to the null object.

The signatures of other tools are verified as well, in the formats above, with or without signed attributes, and RSA signatures with PKCS #1 v1.5 or PSS padding.

### Tell the signatures from the document time stamps

A document time stamp is in the result of [Verify](cref:Meziantou.Framework.Pdf.Signing.PdfSignatureVerifier.Verify) as a signature is, with [IsDocumentTimestamp](cref:Meziantou.Framework.Pdf.Signing.PdfSignatureInfo.IsDocumentTimestamp) set. It proves that the document existed at a date, as the time stamp authority attests it. It does not prove that a person agrees with the document: a time stamp authority stamps what it is sent, without reading it, and anybody can ask for a time stamp.

A document that nobody signed can have a document time stamp that is valid, that covers the whole document, and that is trusted when the root of its authority is one of the trusted roots. Test [IsDocumentTimestamp](cref:Meziantou.Framework.Pdf.Signing.PdfSignatureInfo.IsDocumentTimestamp) before you accept a document as signed, as the examples of this page do.

### Check the trust

With [PdfSignatureVerificationOptions](cref:Meziantou.Framework.Pdf.Signing.PdfSignatureVerificationOptions), [Verify](cref:Meziantou.Framework.Pdf.Signing.PdfSignatureVerifier.Verify) also builds the chain of the certificate of each signer to the trusted roots, and checks the revocation of its certificates:

<!-- ref:../../../tests/Meziantou.Framework.Pdf.Tests/PdfSignerTests.cs;region=PdfSigning_VerifyTrust;format=md-fenced-code-block;dedent=true -->
```csharp
// The chains are built to the trusted roots at the time of the time stamp, and the revocation of their
// certificates is checked offline with the OCSP responses and the revocation lists of the document
var verificationOptions = new PdfSignatureVerificationOptions();
verificationOptions.TrustedRoots.Add(trustedRoot);
verificationOptions.TrustedRoots.Add(timestampRoot);

// A document time stamp proves a date, not the agreement of a person: a document can have one without being signed
var signature = PdfSignatureVerifier.Verify(file, options: null, verificationOptions).SingleOrDefault(item => !item.IsDocumentTimestamp);
var isTrusted = signature is not null && signature.IsValid && signature.IsTrusted == true && signature.RevocationStatus == PdfRevocationStatus.Good

    // Without a certification, IsValid accepts every change made after the signature: the validation data and the
    // time stamps are the only ones accepted here
    && (signature.CoversWholeDocument || signature.Modifications.All(modification => modification.Kind is PdfModificationKind.ValidationData or PdfModificationKind.DocumentTimestamp));
```
<!-- endref -->

| [PdfSignatureVerificationOptions](cref:Meziantou.Framework.Pdf.Signing.PdfSignatureVerificationOptions) | Default | Sets |
| --- | --- | --- |
| [TrustedRoots](cref:Meziantou.Framework.Pdf.Signing.PdfSignatureVerificationOptions.TrustedRoots) | Empty | The trusted root certificates, of the signers and of the time stamp authorities |
| [TrustMode](cref:Meziantou.Framework.Pdf.Signing.PdfSignatureVerificationOptions.TrustMode) | `CustomRootTrust` | `CustomRootTrust` trusts the roots of [TrustedRoots](cref:Meziantou.Framework.Pdf.Signing.PdfSignatureVerificationOptions.TrustedRoots) only, `System` the roots of the system |
| [ExtraCertificates](cref:Meziantou.Framework.Pdf.Signing.PdfSignatureVerificationOptions.ExtraCertificates) | Empty | Intermediate certificates the document does not embed |
| [TrustServiceProviders](cref:Meziantou.Framework.Pdf.Signing.PdfSignatureVerificationOptions.TrustServiceProviders) | Empty | The trust services, such as the [EU trusted lists](06-TrustedLists.md), whose certificates are trust anchors |
| [CheckRevocationOnline](cref:Meziantou.Framework.Pdf.Signing.PdfSignatureVerificationOptions.CheckRevocationOnline) | `false` | Checks online, with the system, the revocation of the certificates the data of the document does not cover, and downloads the missing certificates: see [Check the revocation online](#check-the-revocation-online) |
| [OnlineTimeout](cref:Meziantou.Framework.Pdf.Signing.PdfSignatureVerificationOptions.OnlineTimeout) | 1 minute | The maximum time of the online checks, for all the signatures of the document |
| [VerificationTime](cref:Meziantou.Framework.Pdf.Signing.PdfSignatureVerificationOptions.VerificationTime) | Now | The time the signatures without a trusted time stamp are checked at |

- The chain of a signer is built from the certificates the signature embeds, those of the document security store and those of the options. It is checked at the time of the time stamp of the signature when the time stamp is valid and its authority is trusted ([IsTimestampTrusted](cref:Meziantou.Framework.Pdf.Signing.PdfSignatureInfo.IsTimestampTrusted)), so that a signature stays valid after its certificate expires, and at [VerificationTime](cref:Meziantou.Framework.Pdf.Signing.PdfSignatureVerificationOptions.VerificationTime) otherwise. A document time stamp is checked at its own time. [ValidationTime](cref:Meziantou.Framework.Pdf.Signing.PdfSignatureInfo.ValidationTime) tells which time was used. Add the roots of the time stamp authorities to [TrustedRoots](cref:Meziantou.Framework.Pdf.Signing.PdfSignatureVerificationOptions.TrustedRoots) too.
- [TrustedRoots](cref:Meziantou.Framework.Pdf.Signing.PdfSignatureVerificationOptions.TrustedRoots) is one list for the signers and the time stamp authorities: a root added for the time stamps is trusted for the signers too, so a signer whose certificate comes from this root is trusted. When this matters, also check the issuer of [Certificate](cref:Meziantou.Framework.Pdf.Signing.PdfSignatureInfo.Certificate).
- The usages of the certificate of a signer must allow the signature of a document. When the certificate has a key usage, it must have `digitalSignature` or `nonRepudiation`. When it has an extended key usage, it must have `anyExtendedKeyUsage`, or a purpose other than `serverAuth`, `clientAuth`, `timeStamping` and `OCSPSigning`, such as the protection of emails, the signature of documents or a purpose of its authority; a certificate that has `clientAuth` only, as those of some identity cards, is accepted. Otherwise, [IsTrusted](cref:Meziantou.Framework.Pdf.Signing.PdfSignatureInfo.IsTrusted) is `false` and [ChainStatus](cref:Meziantou.Framework.Pdf.Signing.PdfSignatureInfo.ChainStatus) has `NotValidForUsage`. A signer whose certificate cannot be read, or has an extension that cannot be read, is not trusted. The certificate of a time stamp authority must have the `timeStamping` purpose: a time stamp is not valid without it.
- The revocation is checked offline by default, with the OCSP responses and the revocation lists of the document security store and of the `adbe-revocationInfoArchival` attribute of the signature: a response or a list counts when its signature is valid (an OCSP response signed by the issuer of the certificate or by a responder it delegated), and when it was issued after the validation time or is valid until after it. A response or a list from the future, one with a critical extension that the library does not know, and one that was issued after the end of the validity of the certificate (unless it has the `archive-cutoff` or `expiredCertsOnCRL` extension) do not say that a certificate is good. A list must also be about the certificate: a delta list, an indirect list, a list of some revocation reasons, a list of the certificates of the authorities for the certificate of a person, or the list of another distribution point does not say that it is good. A certificate that one of these responses or lists revokes is revoked. A response of a delegated responder that a list of the document revokes does not say that a certificate is good either. [RevocationStatus](cref:Meziantou.Framework.Pdf.Signing.PdfSignatureInfo.RevocationStatus) is `Revoked` when a certificate of the chain is revoked at the validation time, `Good` when every certificate but the root is covered, and `Unknown` otherwise. The certificate that an authority issues to itself when it renews its key has the name of the root, but it is not the root: it must be covered too.
- A certificate, a list or a response that the document has many times is read once. Up to 20,000 signatures of revocation data (the lists, the OCSP responses and the certificates of their responders) are checked for a document, which is far more than a document with hundreds of signatures needs. After that, a certificate is [Unknown](cref:Meziantou.Framework.Pdf.Signing.PdfRevocationStatus.Unknown), unless the data that was checked revokes it.
- The system (`X509Chain`) decides whether the names of the certificates respect the name constraints of their authorities (RFC 5280, 4.2.1.10), and the systems do not compare the names in the same way. macOS compares the directory names as they are encoded: a name that an authority excludes is accepted when the certificate has it with another string type (`PrintableString` and `UTF8String`), another case or other spaces. Linux and Windows refuse these certificates. When the constraints of an authority matter to your application, verify the signatures on Linux or Windows, or compare the names yourself.
- [IsTrusted](cref:Meziantou.Framework.Pdf.Signing.PdfSignatureInfo.IsTrusted) is `true` when the chain is built to a trusted root without error and the usages of the certificate allow the signature of a document ([ChainStatus](cref:Meziantou.Framework.Pdf.Signing.PdfSignatureInfo.ChainStatus) is `NoError`) and no certificate of the chain is revoked. It does not require revocation evidence, and says nothing about the signature itself, nor about what was added after it, nor whether it is the signature of a person: check [IsValid](cref:Meziantou.Framework.Pdf.Signing.PdfSignatureInfo.IsValid) and [IsDocumentTimestamp](cref:Meziantou.Framework.Pdf.Signing.PdfSignatureInfo.IsDocumentTimestamp) too, [CoversWholeDocument](cref:Meziantou.Framework.Pdf.Signing.PdfSignatureInfo.CoversWholeDocument) or [Modifications](cref:Meziantou.Framework.Pdf.Signing.PdfSignatureInfo.Modifications), and [RevocationStatus](cref:Meziantou.Framework.Pdf.Signing.PdfSignatureInfo.RevocationStatus) when the application requires evidence of the revocation status.
- [IsValid](cref:Meziantou.Framework.Pdf.Signing.PdfSignatureInfo.IsValid) does not depend on the trust: it means the same with and without verification options.
- With [TrustServiceProviders](cref:Meziantou.Framework.Pdf.Signing.PdfSignatureVerificationOptions.TrustServiceProviders), the first provider that knows a service for the certificate of the signer gives [TrustService](cref:Meziantou.Framework.Pdf.Signing.PdfSignatureInfo.TrustService): its status at the validation time, and whether it is qualified. The certificates of a service that is granted are trust anchors of the chain, as [TrustedRoots](cref:Meziantou.Framework.Pdf.Signing.PdfSignatureVerificationOptions.TrustedRoots). See [Trusted lists](06-TrustedLists.md).

#### Check the revocation online

With [CheckRevocationOnline](cref:Meziantou.Framework.Pdf.Signing.PdfSignatureVerificationOptions.CheckRevocationOnline), the system (`X509Chain`) downloads the certificates that are missing in the chain, and checks the revocation of the chain online when the data of the document does not cover all its certificates:

- When the data of the document covers every certificate of the chain, nothing is checked online: a revocation that is newer than this data is not found.
- The system checks the whole chain. A certificate it reports as revoked is `Revoked`, even when the data of the document says that it is good, unless this data was issued at or after the validation time: it then proves that the certificate was not revoked at that time, and the certificate stays `Good`. Without such data, a certificate that was revoked after the validation time can be `Revoked` too, depending on the system: Windows compares the date of the revocation with the validation time, Linux and macOS can report every revocation.
- A check without an answer gives `Unknown`, and [IsTrusted](cref:Meziantou.Framework.Pdf.Signing.PdfSignatureInfo.IsTrusted) can be `true`: require [RevocationStatus](cref:Meziantou.Framework.Pdf.Signing.PdfSignatureInfo.RevocationStatus) to be `Good`.
- The addresses come from the certificates of the signatures, so the author of the document chooses them. The system contacts them itself, over HTTP and, on Windows, LDAP: there is no `HttpClient` to restrict them. The addresses of the issuers are contacted before the chain is known, so also for a signer that is not trusted. A server that handles documents it does not trust should leave the option off, and download the data with [AddValidationDataAsync](cref:Meziantou.Framework.Pdf.Signing.PdfSigner.AddValidationDataAsync) and an `HttpClient` that cannot reach the internal addresses of its network, or restrict the network of the process.
- The system can keep what it downloads: on Windows, a later offline verification can use the intermediate certificates and the revocation data of an online one. The trusted roots do not change.
- [OnlineTimeout](cref:Meziantou.Framework.Pdf.Signing.PdfSignatureVerificationOptions.OnlineTimeout) limits the time of the online checks of a document. The time that is left is shared between the addresses of a chain, up to 15 seconds for each. The certificates that are not checked in this time are `Unknown`. The overload of [Verify](cref:Meziantou.Framework.Pdf.Signing.PdfSignatureVerifier.Verify) with a `CancellationToken` checks its token between the signatures, while it searches the revocation data of the document, and between the online checks, but cannot interrupt a check of the system.

## Remove signatures

[PdfDocument.RemoveSignatures](cref:Meziantou.Framework.Pdf.PdfDocument.RemoveSignatures) removes the signatures of a document, for instance to edit a signed draft and sign it again:

<!-- ref:../../../tests/Meziantou.Framework.Pdf.Tests/PdfSignerTests.cs;region=PdfSigning_RemoveSignatures;format=md-fenced-code-block;dedent=true -->
```csharp
var document = PdfDocument.Open(signedFile);
var result = document.RemoveSignatures();

// A full save: an incremental save would keep the signed revision in the file
var unsigned = document.ToByteArray();
```
<!-- endref -->

- The signature fields stay in the form, unsigned, with an empty appearance: they can be signed again. [RemoveFields](cref:Meziantou.Framework.Pdf.Signing.PdfSignatureRemovalOptions.RemoveFields) removes them and their widgets instead.
- The document time stamps are removed with their fields, unless [IncludeDocumentTimestamps](cref:Meziantou.Framework.Pdf.Signing.PdfSignatureRemovalOptions.IncludeDocumentTimestamps) is `false`.
- The certification of the document (the `DocMDP` and `UR3` entries of the permissions of the catalog) is removed, and the signature flags of the form are computed again.
- The document security store (the validation data of the signatures) is removed when no signature is left, unless [RemoveValidationData](cref:Meziantou.Framework.Pdf.Signing.PdfSignatureRemovalOptions.RemoveValidationData) is `false`.
- [PdfSignatureRemovalResult](cref:Meziantou.Framework.Pdf.Signing.PdfSignatureRemovalResult) gives the fields that were cleared and removed. Save the document in full ([Save](cref:Meziantou.Framework.Pdf.PdfDocument.Save) or `ToByteArray`): an incremental save appends the changes, and the signed revision stays in the file.

[PdfSignatureField.ClearSignature](cref:Meziantou.Framework.Pdf.PdfSignatureField.ClearSignature) removes the signature of one field, and keeps its lock (`/Lock`) and its seed values (`/SV`), which apply to the next signature.
