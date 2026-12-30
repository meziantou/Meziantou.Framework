using System.Security.Cryptography;
using System.Security.Cryptography.Pkcs;
using System.Security.Cryptography.X509Certificates;
using Meziantou.Framework.Fuzzing;

namespace Meziantou.Framework.Email.Fuzz;

/// <summary>
/// The S/MIME reader recognizes any input or not, checks the signatures of any signed entity, and decrypts any encrypted
/// entity, or throws one of the documented exceptions. A verification has a result per signer, valid exactly when the
/// signature is, and the content of a signed or decrypted entity is checked the same way. A valid clear-signed entity has only
/// its content and its signature, and a signature that is valid with a chain policy is valid without it.
/// </summary>
public static partial class EmailFuzzTargets
{
    private static readonly Lazy<X509Certificate2> SmimeCertificate = new(CreateSmimeCertificate);

    // AES-128, AES-256, triple DES and DES
    private static readonly string[] SmimeContentAlgorithms = ["2.16.840.1.101.3.4.1.2", "2.16.840.1.101.3.4.1.42", "1.2.840.113549.3.7", "1.3.14.3.2.7"];

    private static readonly byte[][] SmimeTokens =
    FuzzDictionary.Binary([
        "Content-Type: multipart/signed; protocol=\"application/pkcs7-signature\"; micalg=sha-256; boundary=b\r\n", "Content-Type: application/pkcs7-signature\r\n",
        "Content-Type: application/pkcs7-mime; smime-type=signed-data\r\n", "Content-Type: application/pkcs7-mime; smime-type=enveloped-data\r\n", "smime-type=authEnveloped-data",
        "application/x-pkcs7-mime", "application/x-pkcs7-signature", "Content-Transfer-Encoding: base64\r\n", "--b\r\n", "--b--\r\n", "\r\n",
        BinaryToken([0x30, 0x82]), BinaryToken([0x06, 0x09, 0x2A, 0x86, 0x48, 0x86, 0xF7, 0x0D, 0x01, 0x07, 0x02]), BinaryToken([0x06, 0x09, 0x2A, 0x86, 0x48, 0x86, 0xF7, 0x0D, 0x01, 0x07, 0x03]),
    ]);

    [FuzzTarget("smime-read")]
    [FuzzSeedSource(nameof(GetSmimeSeeds))]
    [FuzzDictionary(nameof(SmimeTokens))]
    internal static void SmimeRead(ReadOnlySpan<byte> data)
    {
        var message = MimeMessage.Load(data.ToArray());
        CheckSmime(message.Body, depth: 0);
    }

    /// <summary>
    /// The first byte selects the algorithm of an enveloped data, and the rest is the key encrypted for the certificate, of any
    /// length: the content is decrypted only with the key it was encrypted with, or by chance to another content, and the
    /// failures all have the same message.
    /// </summary>
    [FuzzTarget("smime-decrypt-key", MaxLength = 256)]
    [FuzzSeedSource(nameof(GetSmimeKeySeeds))]
    internal static void SmimeDecryptKey(byte algorithm, ReadOnlySpan<byte> key)
    {
        using var publicKey = SmimeCertificate.Value.GetRSAPublicKey()!;
        var envelope = new EnvelopedCms(new ContentInfo("Content-Type: text/plain\r\n\r\nHello\r\n"u8.ToArray()), new AlgorithmIdentifier(new Oid(FuzzReader.Pick(SmimeContentAlgorithms, algorithm))));
        envelope.Encrypt(new CmsRecipient(SmimeCertificate.Value));
        var content = envelope.Encode();
        envelope.Decode(content);

        // PKCS #1 v1.5 adds at least 11 bytes
        var maxLength = (publicKey.KeySize / 8) - 11;
        var encryptedKey = publicKey.Encrypt(key.Length > maxLength ? key[..maxLength] : key, RSAEncryptionPadding.Pkcs1);
        encryptedKey.CopyTo(content, content.AsSpan().IndexOf(envelope.RecipientInfos[0].EncryptedKey));
        try
        {
            Smime.Decrypt(CreatePkcs7Part(content, "enveloped-data"), [SmimeCertificate.Value]);
        }
        catch (CryptographicException ex)
        {
            FuzzAssert.Equal("The content cannot be decrypted.", ex.Message, "The message tells why the content cannot be decrypted");
        }
        catch (InvalidEmailDataException)
        {
            // A content decrypted by chance
        }
    }

    private static IEnumerable<(string Name, byte[] Data)> GetSmimeKeySeeds()
    {
        for (byte algorithm = 0; algorithm < SmimeContentAlgorithms.Length; algorithm++)
        {
            foreach (var length in (int[])[0, 1, 8, 16, 24, 32, 200])
            {
                yield return ($"algorithm-{algorithm}-key-{length}", [algorithm, .. new byte[length]]);
            }
        }
    }

    private static void CheckSmime(MimeEntity entity, int depth)
    {
        var format = Smime.GetFormat(entity);
        switch (format)
        {
            case SmimeFormat.ClearSigned or SmimeFormat.OpaqueSigned:
                SmimeSignedContent result;
                try
                {
                    result = Smime.Verify(entity, verifySignatureOnly: true);
                }
                catch (InvalidEmailDataException)
                {
                    return;
                }

                FuzzAssert.Equal(result.Signatures.Count > 0 && result.Signatures.All(signature => signature.Error is null), result.IsValid, "The result of the verification does not match its signatures");
                FuzzAssert.True(format != SmimeFormat.ClearSigned || ((MimeMultipart)entity).Parts.Count == 2, "A clear-signed entity with parts that are not signed was verified");
                foreach (var signature in result.Signatures)
                {
                    FuzzAssert.True(signature.EmailAddresses.All(address => signature.MatchesAddress(new MailboxAddress(null, address))), "A signature does not match an address of its certificate");
                }

                if (Smime.Verify(entity, CreateSmimeChainPolicy()).IsValid)
                {
                    FuzzAssert.True(result.IsValid, "A signature is valid only with a chain policy");
                }

                if (depth < 4)
                {
                    CheckSmime(result.Content, depth + 1);
                }

                break;

            case SmimeFormat.Encrypted:
                MimeEntity decrypted;
                try
                {
                    decrypted = Smime.Decrypt(entity, [SmimeCertificate.Value]);
                }
                catch (Exception ex) when (ex is InvalidEmailDataException or UnsupportedEmailFeatureException or CryptographicException)
                {
                    return;
                }

                if (depth < 4)
                {
                    CheckSmime(decrypted, depth + 1);
                }

                break;

            default:
                try
                {
                    Smime.Verify(entity);
                    FuzzAssert.Fail("An entity that is not signed was verified");
                }
                catch (InvalidOperationException)
                {
                }

                break;
        }
    }

    private static IEnumerable<(string Name, byte[] Data)> GetSmimeSeeds()
    {
        var certificate = SmimeCertificate.Value;
        var content = new MimePart();
        content.SetText("Hello\r\nworld\r\n");
        var contentBytes = Serialize(content);

        // Clear-signed: the content, then the detached signature
        var detached = new SignedCms(new ContentInfo(contentBytes), detached: true);
        detached.ComputeSignature(new System.Security.Cryptography.Pkcs.CmsSigner(certificate));
        var signed = CreateSigned(content, detached.Encode());
        yield return ("clear-signed", CreateMessage(signed));

        // A third part, which the signature does not cover
        signed.Parts.Add(content);
        yield return ("clear-signed-three-parts", CreateMessage(signed));
        signed.Parts.RemoveAt(2);

        // A certificate whose public key is malformed, and a digest algorithm that .NET does not support (SHAKE256 instead of SHA-256)
        var malformedKey = detached.Encode();
        malformedKey[malformedKey.AsSpan().IndexOf(certificate.PublicKey.EncodedKeyValue.RawData)] = 0x31;
        yield return ("malformed-key", CreateMessage(CreateSigned(content, malformedKey)));

        var unsupportedDigest = detached.Encode();
        ReadOnlyMemory<byte> sha256 = new byte[] { 0x60, 0x86, 0x48, 0x01, 0x65, 0x03, 0x04, 0x02, 0x01 };
        for (var index = unsupportedDigest.AsSpan().IndexOf(sha256.Span); index >= 0; index = unsupportedDigest.AsSpan().IndexOf(sha256.Span))
        {
            unsupportedDigest[index + 8] = 0x0C;
        }

        yield return ("unsupported-digest", CreateMessage(CreateSigned(content, unsupportedDigest)));

        // Opaque-signed: the content inside the signature
        var opaque = new SignedCms(new ContentInfo(contentBytes));
        opaque.ComputeSignature(new System.Security.Cryptography.Pkcs.CmsSigner(certificate));
        yield return ("opaque-signed", CreateMessage(CreatePkcs7Part(opaque.Encode(), "signed-data")));

        // Encrypted for the certificate, then a signed entity encrypted
        var envelope = new EnvelopedCms(new ContentInfo(contentBytes));
        envelope.Encrypt(new CmsRecipient(certificate));
        yield return ("encrypted", CreateMessage(CreatePkcs7Part(envelope.Encode(), "enveloped-data")));

        var signedEnvelope = new EnvelopedCms(new ContentInfo(Serialize(signed)));
        signedEnvelope.Encrypt(new CmsRecipient(certificate));
        yield return ("signed-encrypted", CreateMessage(CreatePkcs7Part(signedEnvelope.Encode(), "enveloped-data")));
    }

    private static MimeMultipart CreateSigned(MimeEntity content, byte[] signatureContent)
    {
        var signature = new MimePart();
        signature.SetContent(signatureContent);
        signature.ContentType = new MimeContentType("application", "pkcs7-signature");
        var signed = new MimeMultipart("signed");
        var contentType = signed.ContentType;
        contentType.Parameters["protocol"] = "application/pkcs7-signature";
        contentType.Parameters["micalg"] = "sha-256";
        contentType.Boundary = "signed-boundary";
        signed.ContentType = contentType;
        signed.Parts.Add(content);
        signed.Parts.Add(signature);
        return signed;
    }

    /// <summary>A policy that trusts only the certificate of the seeds, and does not use the network.</summary>
    private static X509ChainPolicy CreateSmimeChainPolicy() => new()
    {
        TrustMode = X509ChainTrustMode.CustomRootTrust,
        CustomTrustStore = { SmimeCertificate.Value },
        RevocationMode = X509RevocationMode.NoCheck,
        DisableCertificateDownloads = true,
    };

    private static MimePart CreatePkcs7Part(byte[] content, string smimeType)
    {
        var part = new MimePart();
        part.SetContent(content);
        var contentType = new MimeContentType("application", "pkcs7-mime");
        contentType.Parameters["smime-type"] = smimeType;
        contentType.Name = "smime.p7m";
        part.ContentType = contentType;
        return part;
    }

    private static byte[] CreateMessage(MimeEntity body)
    {
        var message = new MimeMessage { Subject = "S/MIME", Body = body };
        return message.ToByteArray();
    }

    private static byte[] Serialize(MimeEntity entity)
    {
        using var stream = new MemoryStream();
        entity.WriteTo(stream);
        return stream.ToArray();
    }

    private static X509Certificate2 CreateSmimeCertificate()
    {
        using var rsa = RSA.Create(2048);
        var request = new CertificateRequest("CN=fuzz@example.com", rsa, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        using var certificate = request.CreateSelfSigned(new DateTimeOffset(2020, 1, 1, 0, 0, 0, TimeSpan.Zero), new DateTimeOffset(2100, 1, 1, 0, 0, 0, TimeSpan.Zero));

        // macOS does not support EphemeralKeySet: the key goes to a temporary keychain instead
        var keyStorageFlags = OperatingSystem.IsMacOS() ? X509KeyStorageFlags.DefaultKeySet : X509KeyStorageFlags.EphemeralKeySet;
        return X509CertificateLoader.LoadPkcs12(certificate.Export(X509ContentType.Pfx, "fuzz"), "fuzz", keyStorageFlags);
    }
}
