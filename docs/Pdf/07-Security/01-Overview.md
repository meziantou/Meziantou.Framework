---
title: Security
description: Protect documents with passwords and permissions, sign them so that their readers know who wrote them and that they did not change, and remove sensitive content.
---

| To | Use | Page |
| --- | --- | --- |
| Require a password to open a document, or restrict printing and copying | [PdfDocument.Encryption](cref:Meziantou.Framework.Pdf.PdfDocument.Encryption) | [Encryption](02-Encryption.md) |
| Encrypt a document for the certificates of its recipients | [PdfEncryptionRecipient](cref:Meziantou.Framework.Pdf.PdfEncryptionRecipient) | [Encryption](02-Encryption.md#encrypt-for-certificates) |
| Open an encrypted document | [PdfReadOptions.Password](cref:Meziantou.Framework.Pdf.PdfReadOptions.Password), [PdfReadOptions.Certificate](cref:Meziantou.Framework.Pdf.PdfReadOptions.Certificate) | [Encryption](02-Encryption.md) |
| Embed an encrypted document in a document that every reader opens | [PdfDocument.SetEncryptedPayload](cref:Meziantou.Framework.Pdf.PdfDocument.SetEncryptedPayload) | [Unencrypted wrapper documents](03-UnencryptedWrappers.md) |
| Prove who approved a document, and that it did not change since | [PdfSigner](cref:Meziantou.Framework.Pdf.Signing.PdfSigner) | [Digital signatures](04-DigitalSignatures.md) |
| Check the signatures of a document | [PdfSignatureVerifier](cref:Meziantou.Framework.Pdf.Signing.PdfSignatureVerifier) | [Digital signatures](04-DigitalSignatures.md) |
| Sign with a remote signing service (Cloud Signature Consortium API) | [PdfCscSigner](cref:Meziantou.Framework.Pdf.Signing.PdfCscSigner) | [Digital signatures](04-DigitalSignatures.md#sign-with-a-remote-signing-service-csc) |
| Check that a signer is certified by a trust service of the EU trusted lists | [PdfTrustedLists](cref:Meziantou.Framework.Pdf.TrustedLists.PdfTrustedLists) | [Trusted lists](06-TrustedLists.md) |
| Remove the signatures of a document | [PdfDocument.RemoveSignatures](cref:Meziantou.Framework.Pdf.PdfDocument.RemoveSignatures) | [Remove signatures](04-DigitalSignatures.md#remove-signatures) |
| Remove sensitive text, graphics and images from areas of a page | [PdfPage.Redact](cref:Meziantou.Framework.Pdf.PdfPage.Redact) | [Redaction](05-Redaction.md) |
| Remove every occurrence of a text or of a regular expression from a document | [PdfDocument.RedactText](cref:Meziantou.Framework.Pdf.PdfDocument.RedactText) | [Redact text](05-Redaction.md#redact-text) |

Encryption and signatures protect different things. Encryption hides the content from those who do not have the password or the private key of a recipient; its permissions are honored by the readers, not enforced by the file. A signature does not hide anything: it proves that the signed bytes did not change, and binds them to the certificate of the signer, whom the application must decide to trust.

## In this section

- [Encryption](02-Encryption.md): passwords or certificates, algorithms and permissions, and how to remove or change them.
- [Unencrypted wrapper documents](03-UnencryptedWrappers.md): an encrypted document embedded in a document that is not encrypted.
- [Digital signatures](04-DigitalSignatures.md): PAdES signatures and time stamps, remote signing services, their verification and their removal.
- [Redaction](05-Redaction.md): remove what a page shows in areas, or the occurrences of a text, so that the saved file does not contain it.
- [Trusted lists](06-TrustedLists.md): the trust services of the EU trusted lists, and whether a signer is qualified.
