---
title: S/MIME
description: Check the signatures of signed email messages and decrypt encrypted ones with S/MIME.
---

S/MIME ([RFC 8551]) signs and encrypts email messages with the certificates of their senders and recipients. [Smime](cref:Meziantou.Framework.Email.Smime) reads them: pass the [Body](cref:Meziantou.Framework.Email.MimeMessage.Body) of a message, or any entity of a message.

<!-- ref:../../../tests/Meziantou.Framework.Email.Tests/SmimeTests.cs;region=Smime_Usage;format=md-fenced-code-block;dedent=true -->
```csharp
var message = MimeMessage.Load(bytes);
Assert.Equal(SmimeFormat.Encrypted, Smime.GetFormat(message.Body));

// Decrypt with the certificate of the recipient, which has its private key
var decrypted = Smime.Decrypt(message.Body, [certificate]);
Assert.Equal(SmimeFormat.ClearSigned, Smime.GetFormat(decrypted));

// Check the signature: verifySignatureOnly does not check the chain of the certificate
var signed = Smime.Verify(decrypted, verifySignatureOnly: true);
Assert.True(signed.IsValid);
Assert.Equal("alice@example.com", signed.Signatures.Single().Certificate?.GetNameInfo(X509NameType.EmailName, forIssuer: false));
Assert.Equal("Hello", ((MimePart)signed.Content).GetText().TrimEnd());
```
<!-- endref -->

[GetFormat](cref:Meziantou.Framework.Email.Smime.GetFormat) tells the [structure](cref:Meziantou.Framework.Email.SmimeFormat) of an entity:

| Structure | Content type |
| --- | --- |
| Clear-signed | `multipart/signed` with `protocol="application/pkcs7-signature"`: the content, which any client can read, then the signature |
| Opaque-signed | `application/pkcs7-mime` with `smime-type=signed-data`: the content is inside the signature |
| Encrypted | `application/pkcs7-mime` with `smime-type=enveloped-data` |

A message that does not say its `smime-type` is recognized from the type of its content.

## Check a signature

[Verify](cref:Meziantou.Framework.Email.Smime.Verify) checks the signatures of a signed entity and returns its [Content](cref:Meziantou.Framework.Email.SmimeSignedContent.Content), with a [signature](cref:Meziantou.Framework.Email.SmimeSignature) per signer: its certificate, its signing time, and its [Error](cref:Meziantou.Framework.Email.SmimeSignature.Error) when it is not valid.

A `multipart/signed` must have exactly two parts, the content and its signature: an entity with another part, which the signature does not cover, throws an [InvalidEmailDataException](cref:Meziantou.Framework.Email.InvalidEmailDataException).

### Check the certificates

[Verify](cref:Meziantou.Framework.Email.Smime.Verify) checks the certificates of the signers in one of three ways:

| Call | Checks |
| --- | --- |
| `Verify(entity)` | The signature, then the certificate: its chain up to a root the system trusts, its validity, its revocation and its usage |
| `Verify(entity, chainPolicy)` | The same, with your [X509ChainPolicy](https://learn.microsoft.com/dotnet/api/system.security.cryptography.x509certificates.x509chainpolicy): the roots of a company, the date, whether the revocation is checked |
| `Verify(entity, verifySignatureOnly: true)` | Only that the content was signed by the key of the certificate, which anybody can create |

The usage of a certificate that limits it must allow digital signatures and protecting emails: the certificate of a web server does not sign an email. So must the usage of the authorities of its chain. `extraStore` gives other certificates to build the chains.

`Verify(entity)` checks the revocation online: it sends requests to the addresses that the certificate, and so the sender, gives. In a service, use a chain policy whose `RevocationMode` is `NoCheck` or `Offline` and whose `DisableCertificateDownloads` is `true` when you do not want these requests.

### Check the sender

A signature covers only the [Content](cref:Meziantou.Framework.Email.SmimeSignedContent.Content), not the headers of the message: From, Subject, Date and the others can be changed without breaking it. [IsValid](cref:Meziantou.Framework.Email.SmimeSignedContent.IsValid) tells that a trusted signer signed the content, not that this signer is the sender the message shows. Compare the address of the From header with the ones of the certificate, with [MatchesAddress](cref:Meziantou.Framework.Email.SmimeSignature.MatchesAddress), and show or process only the signed content:

<!-- ref:../../../tests/Meziantou.Framework.Email.Tests/SmimeTests.cs;region=Smime_VerifySender;format=md-fenced-code-block;dedent=true -->
```csharp
var message = MimeMessage.Load(bytes);

// The policy tells which roots are trusted, and whether the revocation is checked
var signed = Smime.Verify(message.Body, chainPolicy);
Assert.True(signed.IsValid);

// The signature does not cover the headers: check that the signer is the sender the message shows
var sender = message.From.Single();
Assert.All(signed.Signatures, signature => Assert.True(signature.MatchesAddress(sender)));

// Only this content is signed
Assert.Equal("Hello", ((MimePart)signed.Content).GetText());
```
<!-- endref -->

[EmailAddresses](cref:Meziantou.Framework.Email.SmimeSignature.EmailAddresses) are the addresses of the certificate: the ones of its subject alternative name, then the ones of its subject.

### Weak algorithms

A signature made with an old algorithm can be valid. [WeakAlgorithms](cref:Meziantou.Framework.Email.SmimeSignature.WeakAlgorithms) lists the MD5 and SHA-1 digests, the RSA keys of fewer than 2048 bits and the elliptic curve keys of fewer than 256 bits, and [HasWeakAlgorithms](cref:Meziantou.Framework.Email.SmimeSignature.HasWeakAlgorithms) tells whether there is one: decide whether to accept such a signature.

### Line breaks

A clear-signed content is checked on the bytes it was read from, with the white space the signature covers, such as the white space after the boundary delimiters of a multipart. A content modified after it was read is not valid any more. A message stored with LF line breaks, such as in an mbox file, is checked in its canonical form too, with CRLF line breaks.

## Decrypt a message

[Decrypt](cref:Meziantou.Framework.Email.Smime.Decrypt) decrypts an encrypted entity with the certificate of one of its recipients, which has its private key; the certificates of the store of the current user are tried too. The decrypted entity is often signed: check it with [Verify](cref:Meziantou.Framework.Email.Smime.Verify). To read a decrypted message as a message, set it as the body: `message.Body = Smime.Decrypt(message.Body, certificates)`.

The encryption hides the content, but does not protect it from changes: somebody who has the encrypted message can modify parts of it without the key, and nothing tells it when the message is decrypted. Only a signature of the decrypted entity tells who wrote it and that it was not modified. Do not load the remote images or follow the links of a decrypted content that is not signed: a modified message can use them to send its text to somebody else.

A malformed content throws an [InvalidEmailDataException](cref:Meziantou.Framework.Email.InvalidEmailDataException), and a content that none of the certificates can decrypt a `CryptographicException`. Its message is the same for all the reasons, such as a certificate that is not the one of a recipient or an encrypted key that is not valid. The `InnerException` has the reason: write it to a log, but do not send it back to the sender of the message, who could use it to find what another message contains.

## Signed messages of Outlook

A clear-signed message in an Outlook data file or an `.msg` file is an item with one attachment, the `multipart/signed`. [EmailMessage.ToMime](cref:Meziantou.Framework.Email.EmailMessage.ToMime) writes it back as the body of the message, with its original bytes: check the signature of the [Body](cref:Meziantou.Framework.Email.MimeMessage.Body) of the result. When you modify the bodies or the attachments of the [EmailMessage](cref:Meziantou.Framework.Email.EmailMessage), the message is written without the signature, which would not be valid.

The library does not sign or encrypt messages, and does not decrypt the authenticated encryption of RFC 5083 (`authEnveloped-data`).

[RFC 8551]: https://www.rfc-editor.org/rfc/rfc8551
