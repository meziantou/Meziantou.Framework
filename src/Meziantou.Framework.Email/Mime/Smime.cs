using System.Formats.Asn1;
using System.Runtime.Versioning;
using System.Security.Cryptography;
using System.Security.Cryptography.Pkcs;
using System.Security.Cryptography.X509Certificates;
using Meziantou.Framework.Email.Internals;

namespace Meziantou.Framework.Email;

/// <summary>
/// Reads the signed and encrypted MIME entities of S/MIME ([RFC 8551]): checks the signatures of clear-signed
/// (<c>multipart/signed</c>) and opaque-signed entities, and decrypts the encrypted ones with the certificate of a
/// recipient. To read a signed or encrypted message, pass its <see cref="MimeMessage.Body"/>.
/// </summary>
/// <example>
/// <code xmlns:ref="urn:meziantou:file-referencer" ref:source="../../../tests/Meziantou.Framework.Email.Tests/SmimeTests.cs" ref:region="Smime_Usage" ref:dedent="true">
/// var message = MimeMessage.Load(bytes);
/// Assert.Equal(SmimeFormat.Encrypted, Smime.GetFormat(message.Body));
///
/// // Decrypt with the certificate of the recipient, which has its private key
/// var decrypted = Smime.Decrypt(message.Body, [certificate]);
/// Assert.Equal(SmimeFormat.ClearSigned, Smime.GetFormat(decrypted));
///
/// // Check the signature: verifySignatureOnly does not check the chain of the certificate
/// var signed = Smime.Verify(decrypted, verifySignatureOnly: true);
/// Assert.True(signed.IsValid);
/// Assert.Equal("alice@example.com", signed.Signatures.Single().Certificate?.GetNameInfo(X509NameType.EmailName, forIssuer: false));
/// Assert.Equal("Hello", ((MimePart)signed.Content).GetText().TrimEnd());
/// </code>
/// </example>
[UnsupportedOSPlatform("browser")]
public static class Smime
{
    private const string SignedDataOid = "1.2.840.113549.1.7.2";
    private const string EnvelopedDataOid = "1.2.840.113549.1.7.3";
    private const string AuthEnvelopedDataOid = "1.2.840.113549.1.9.16.1.23";
    private const string EmailProtectionOid = "1.3.6.1.5.5.7.3.4";
    private const string AnyExtendedKeyUsageOid = "2.5.29.37.0";

    /// <summary>Returns the S/MIME structure of an entity, from its content type, and from the content of its signature or encryption when the content type does not say it.</summary>
    /// <param name="entity">The entity, such as the body of a message.</param>
    /// <returns>The structure, or <see cref="SmimeFormat.None"/>.</returns>
    public static SmimeFormat GetFormat(MimeEntity entity)
    {
        ArgumentNullException.ThrowIfNull(entity);
        var contentType = entity.ContentType;
        if (entity is MimeMultipart && contentType.IsMimeType("multipart", "signed"))
        {
            var protocol = contentType.Parameters.TryGetValue("protocol", out var value) ? value.Trim() : "";
            return protocol.Equals("application/pkcs7-signature", StringComparison.OrdinalIgnoreCase) || protocol.Equals("application/x-pkcs7-signature", StringComparison.OrdinalIgnoreCase)
                ? SmimeFormat.ClearSigned
                : SmimeFormat.None;
        }

        if (entity is not MimePart part || !IsPkcs7Mime(contentType))
        {
            return SmimeFormat.None;
        }

        var type = contentType.Parameters.TryGetValue("smime-type", out var smimeType) ? smimeType.Trim() : "";
        if (type.Equals("signed-data", StringComparison.OrdinalIgnoreCase))
        {
            return SmimeFormat.OpaqueSigned;
        }

        if (type.Equals("enveloped-data", StringComparison.OrdinalIgnoreCase) || type.Equals("authEnveloped-data", StringComparison.OrdinalIgnoreCase))
        {
            return SmimeFormat.Encrypted;
        }

        // RFC 8551 3.2.2: a sender can omit smime-type; the type of the CMS content tells it
        try
        {
            return ContentInfo.GetContentType(part.GetContent()).Value switch
            {
                SignedDataOid => SmimeFormat.OpaqueSigned,
                EnvelopedDataOid or AuthEnvelopedDataOid => SmimeFormat.Encrypted,
                _ => SmimeFormat.None,
            };
        }
        catch (Exception ex) when (IsCmsException(ex))
        {
            return SmimeFormat.None;
        }
    }

    /// <summary>
    /// Checks the signatures of a signed entity, and returns its content. The signatures cover only <see cref="SmimeSignedContent.Content"/>,
    /// not the headers of the message. A valid signature does not tell that the signer is the sender of the message: compare the
    /// address of the From header with the certificate (<see cref="SmimeSignature.MatchesAddress"/>).
    /// </summary>
    /// <param name="entity">A clear-signed or opaque-signed entity (see <see cref="GetFormat"/>).</param>
    /// <param name="verifySignatureOnly"><see langword="false"/> to also check the certificates of the signers: their chain of trust up to a root the system trusts, their validity, their revocation (online) and their usage, which must allow signing emails; <see langword="true"/> to check only that the content was signed by the keys of the certificates.</param>
    /// <param name="extraStore">Certificates used to find the certificates of the signers and to build their chains, or <see langword="null"/>.</param>
    /// <param name="options">The options to read the content of an opaque signature, or <see langword="null"/> for the default options.</param>
    /// <returns>The content and the result of the verification of each signature.</returns>
    /// <exception cref="InvalidOperationException">The entity is not signed.</exception>
    /// <exception cref="InvalidEmailDataException">The signature is malformed, or the <c>multipart/signed</c> does not have exactly two parts, a content and its signature.</exception>
    public static SmimeSignedContent Verify(MimeEntity entity, bool verifySignatureOnly = false, X509Certificate2Collection? extraStore = null, MimeReadOptions? options = null) =>
        VerifyEntity(entity, verifySignatureOnly ? null : new X509ChainPolicy(), extraStore, options);

    /// <summary>
    /// Checks the signatures of a signed entity and the certificates of the signers with a chain policy, such as one that trusts
    /// the root of a company or that does not check the revocation online, and returns its content.
    /// </summary>
    /// <param name="entity">A clear-signed or opaque-signed entity (see <see cref="GetFormat"/>).</param>
    /// <param name="chainPolicy">The policy to build the chains of the certificates. It is not modified. The usage of the certificates is checked too: they must allow signing emails, and so must the authorities of their chains.</param>
    /// <param name="extraStore">Certificates used to find the certificates of the signers and to build their chains, or <see langword="null"/>.</param>
    /// <param name="options">The options to read the content of an opaque signature, or <see langword="null"/> for the default options.</param>
    /// <returns>The content and the result of the verification of each signature.</returns>
    /// <exception cref="InvalidOperationException">The entity is not signed.</exception>
    /// <exception cref="InvalidEmailDataException">The signature is malformed, or the <c>multipart/signed</c> does not have exactly two parts, a content and its signature.</exception>
    public static SmimeSignedContent Verify(MimeEntity entity, X509ChainPolicy chainPolicy, X509Certificate2Collection? extraStore = null, MimeReadOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(chainPolicy);
        return VerifyEntity(entity, chainPolicy, extraStore, options);
    }

    /// <summary>Checks the signatures of a signed entity, and the certificates of the signers when there is a policy to build their chains.</summary>
    private static SmimeSignedContent VerifyEntity(MimeEntity entity, X509ChainPolicy? chainPolicy, X509Certificate2Collection? extraStore, MimeReadOptions? options)
    {
        ArgumentNullException.ThrowIfNull(entity);
        options ??= MimeReadOptions.Default;
        extraStore ??= [];
        switch (GetFormat(entity))
        {
            case SmimeFormat.ClearSigned:
                return VerifyDetached((MimeMultipart)entity, chainPolicy, extraStore);

            case SmimeFormat.OpaqueSigned:
                var cms = new SignedCms();
                Decode(() => cms.Decode(((MimePart)entity).GetContent()));
                return new SmimeSignedContent(MimeParser.ParseEntity(cms.ContentInfo.Content, options), CheckSignatures(cms, chainPolicy, extraStore));

            default:
                throw new InvalidOperationException("The entity is not signed with S/MIME: it is not a multipart/signed or an application/pkcs7-mime of signed data.");
        }
    }

    /// <summary>
    /// Decrypts an encrypted entity with the certificate of one of its recipients, and returns the entity it contains, which can be
    /// signed too. The encryption hides the content but does not protect it from changes: only a signature of the decrypted entity,
    /// checked with <see cref="Verify(MimeEntity, bool, X509Certificate2Collection?, MimeReadOptions?)"/>, tells who wrote it and that it was not modified.
    /// </summary>
    /// <param name="entity">An encrypted entity (see <see cref="GetFormat"/>).</param>
    /// <param name="certificates">Certificates with their private key; the certificates of the store of the current user are used too.</param>
    /// <param name="options">The options to read the decrypted entity, or <see langword="null"/> for the default options.</param>
    /// <returns>The decrypted entity.</returns>
    /// <exception cref="InvalidOperationException">The entity is not encrypted.</exception>
    /// <exception cref="InvalidEmailDataException">The encrypted content is malformed.</exception>
    /// <exception cref="UnsupportedEmailFeatureException">The content uses authenticated encryption (<c>authEnveloped-data</c>), which the library does not support.</exception>
    /// <exception cref="CryptographicException">
    /// The content cannot be decrypted: no certificate is the certificate of a recipient with its private key, or the encrypted key or the
    /// content is not valid. The message is the same in all the cases; the <see cref="Exception.InnerException"/> has the reason.
    /// </exception>
    public static MimeEntity Decrypt(MimeEntity entity, X509Certificate2Collection certificates, MimeReadOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(entity);
        ArgumentNullException.ThrowIfNull(certificates);
        if (GetFormat(entity) != SmimeFormat.Encrypted)
        {
            throw new InvalidOperationException("The entity is not encrypted with S/MIME: it is not an application/pkcs7-mime of enveloped data.");
        }

        var content = ((MimePart)entity).GetContent();
        if (TryGetContentType(content) == AuthEnvelopedDataOid)
        {
            throw new UnsupportedEmailFeatureException("The content uses authenticated encryption (authEnveloped-data, RFC 5083), which is not supported.");
        }

        var cms = new EnvelopedCms();
        Decode(() => cms.Decode(content));
        try
        {
            cms.Decrypt(certificates);
        }
        catch (Exception ex) when (IsCmsException(ex))
        {
            // The same message for all the failures: the one of .NET tells whether the padding of the encrypted key is valid
            throw new CryptographicException("The content cannot be decrypted.", ex);
        }

        return MimeParser.ParseEntity(cms.ContentInfo.Content, options ?? MimeReadOptions.Default);
    }

    private static bool IsSignature(MimeContentType contentType) => contentType.IsMimeType("application", "pkcs7-signature") || contentType.IsMimeType("application", "x-pkcs7-signature");

    private static bool IsPkcs7Mime(MimeContentType contentType) => contentType.IsMimeType("application", "pkcs7-mime") || contentType.IsMimeType("application", "x-pkcs7-mime");

    private static string? TryGetContentType(byte[] content)
    {
        try
        {
            return ContentInfo.GetContentType(content).Value;
        }
        catch (Exception ex) when (IsCmsException(ex))
        {
            return null;
        }
    }

    private static SmimeSignedContent VerifyDetached(MimeMultipart multipart, X509ChainPolicy? chainPolicy, X509Certificate2Collection extraStore)
    {
        // RFC 1847 2.1: exactly two parts, the content then the signature. The signature does not cover another part, which a
        // client would show with the signed content
        if (multipart.Parts is not [var content, MimePart signature] || !IsSignature(signature.ContentType))
        {
            throw new InvalidEmailDataException("The multipart/signed entity does not have exactly two parts, a content and an S/MIME signature.");
        }

        var signatureBytes = signature.GetContent();
        // The bytes the content was read from, unless it was modified since
        var signed = Serialize(content);
        var signatures = VerifyDetached(signed, signatureBytes, chainPolicy, extraStore);
        if (!signatures.All(signature => signature.IsValid))
        {
            // RFC 8551 3.1.1: the content is signed in its canonical form, with CRLF line breaks; a message stored with LF
            // line breaks is checked in that form too
            var canonical = Canonicalize(signed);
            if (canonical.Length != signed.Length)
            {
                var canonicalSignatures = VerifyDetached(canonical, signatureBytes, chainPolicy, extraStore);
                if (canonicalSignatures.Count(signature => signature.IsValid) > signatures.Count(signature => signature.IsValid))
                {
                    signatures = canonicalSignatures;
                }
            }
        }

        return new SmimeSignedContent(content, signatures);
    }

    private static List<SmimeSignature> VerifyDetached(byte[] content, byte[] signature, X509ChainPolicy? chainPolicy, X509Certificate2Collection extraStore)
    {
        var cms = new SignedCms(new ContentInfo(content), detached: true);
        Decode(() => cms.Decode(signature));
        return CheckSignatures(cms, chainPolicy, extraStore);
    }

    private static List<SmimeSignature> CheckSignatures(SignedCms cms, X509ChainPolicy? chainPolicy, X509Certificate2Collection extraStore)
    {
        var result = new List<SmimeSignature>();
        foreach (var signer in cms.SignerInfos)
        {
            string? error = null;
            try
            {
                signer.CheckSignature(extraStore, verifySignatureOnly: true);
                if (chainPolicy is not null)
                {
                    error = CheckCertificate(cms, signer, chainPolicy, extraStore);
                }
            }
            catch (Exception ex) when (IsCmsException(ex))
            {
                error = ex.Message;
            }

            // The details of a malformed signature are not known
            var certificate = TryGet(() => signer.Certificate) ?? TryGet(() => FindCertificate(signer, extraStore));
            var signingTime = TryGet(() => GetSigningTime(signer));
            result.Add(new SmimeSignature(certificate, signingTime, TryGet(() => signer.DigestAlgorithm.Value), TryGet(() => signer.SignatureAlgorithm.Value), error));
        }

        return result;
    }

    /// <summary>Returns why the certificate of a signer cannot be trusted to sign emails, or <see langword="null"/>.</summary>
    /// <param name="cms">The signature.</param>
    /// <param name="signer">The signer.</param>
    /// <param name="chainPolicy">The policy to build the chain of the certificate.</param>
    /// <param name="extraStore">The certificates of the caller.</param>
    private static string? CheckCertificate(SignedCms cms, SignerInfo signer, X509ChainPolicy chainPolicy, X509Certificate2Collection extraStore)
    {
        var certificate = signer.Certificate ?? FindCertificate(signer, extraStore);
        if (certificate is null)
        {
            return "The certificate of the signer is not known.";
        }

        // RFC 8550 4.4.2 and 4.4.4: the usages of a certificate that has them must include signing, and protecting emails
        foreach (var extension in certificate.Extensions)
        {
            if (extension is X509KeyUsageExtension keyUsage && (keyUsage.KeyUsages & (X509KeyUsageFlags.DigitalSignature | X509KeyUsageFlags.NonRepudiation)) == X509KeyUsageFlags.None)
            {
                return "The key usage of the certificate does not allow signatures.";
            }

        }

        if (!AllowsEmailProtection(certificate))
        {
            return "The extended key usage of the certificate does not allow signing emails.";
        }

        // The usages of an authority limit the certificates it issues: one for web servers cannot vouch for an email signer
        using var chain = new X509Chain { ChainPolicy = CreateEmailProtectionPolicy(chainPolicy, out var checksUsages) };
        chain.ChainPolicy.ExtraStore.AddRange(cms.Certificates);
        chain.ChainPolicy.ExtraStore.AddRange(extraStore);
        if (chain.Build(certificate))
        {
            if (!checksUsages && !chainPolicy.VerificationFlags.HasFlag(X509VerificationFlags.IgnoreWrongUsage) && !chain.ChainElements.All(element => AllowsEmailProtection(element.Certificate)))
            {
                return "The extended key usage of an authority of the certificate does not allow signing emails.";
            }

            return null;
        }

        var status = string.Join(' ', chain.ChainStatus.Select(status => status.StatusInformation.Trim()).Where(information => information.Length > 0).Distinct(StringComparer.Ordinal));
        return status.Length > 0 ? status : "The chain of the certificate is not valid.";
    }

    /// <summary>Returns a copy of a policy that requires the usage to protect emails.</summary>
    /// <param name="chainPolicy">The policy.</param>
    /// <param name="checksUsages"><see langword="true"/> when the policy checks the usage; <see langword="false"/> when the caller must check it on the certificates of the chain.</param>
    private static X509ChainPolicy CreateEmailProtectionPolicy(X509ChainPolicy chainPolicy, out bool checksUsages)
    {
#if !NET11_0_OR_GREATER
        if (!OperatingSystem.IsWindows())
        {
            // Before .NET 11, a chain does not know anyExtendedKeyUsage ([RFC 5280] 4.2.1.12) on the other platforms than Windows,
            // and refuses the certificates that have it. A usage cannot be removed from a policy: all the other members are copied
            checksUsages = false;
            var copy = new X509ChainPolicy
            {
                DisableCertificateDownloads = chainPolicy.DisableCertificateDownloads,
                RevocationFlag = chainPolicy.RevocationFlag,
                RevocationMode = chainPolicy.RevocationMode,
                TrustMode = chainPolicy.TrustMode,
                UrlRetrievalTimeout = chainPolicy.UrlRetrievalTimeout,
                VerificationFlags = chainPolicy.VerificationFlags,
                VerificationTime = chainPolicy.VerificationTime,
                VerificationTimeIgnored = chainPolicy.VerificationTimeIgnored,
            };
            copy.CustomTrustStore.AddRange(chainPolicy.CustomTrustStore);
            copy.ExtraStore.AddRange(chainPolicy.ExtraStore);
            foreach (var oid in chainPolicy.CertificatePolicy)
            {
                copy.CertificatePolicy.Add(oid);
            }

            foreach (var oid in chainPolicy.ApplicationPolicy)
            {
                if (oid.Value != EmailProtectionOid)
                {
                    copy.ApplicationPolicy.Add(oid);
                }
            }

            return copy;
        }
#endif

        checksUsages = true;
        var result = chainPolicy.Clone();
        if (!result.ApplicationPolicy.Cast<Oid>().Any(oid => oid.Value == EmailProtectionOid))
        {
            result.ApplicationPolicy.Add(new Oid(EmailProtectionOid));
        }

        return result;
    }

    /// <summary>Returns whether a certificate has no extended key usage, or one that allows protecting emails.</summary>
    private static bool AllowsEmailProtection(X509Certificate2 certificate) =>
        certificate.Extensions.OfType<X509EnhancedKeyUsageExtension>().All(extension => extension.EnhancedKeyUsages.Cast<Oid>().Any(oid => oid.Value is EmailProtectionOid or AnyExtendedKeyUsageOid));

    private static DateTimeOffset? GetSigningTime(SignerInfo signer)
    {
        foreach (var attribute in signer.SignedAttributes)
        {
            if (attribute.Values is [Pkcs9SigningTime time, ..])
            {
                return new DateTimeOffset(DateTime.SpecifyKind(time.SigningTime, DateTimeKind.Utc));
            }
        }

        return null;
    }

    private static T? TryGet<T>(Func<T?> getValue)
    {
        try
        {
            return getValue();
        }
        catch (Exception ex) when (IsCmsException(ex))
        {
            return default;
        }
    }

    private static X509Certificate2? FindCertificate(SignerInfo signer, X509Certificate2Collection extraStore)
    {
        foreach (var certificate in extraStore)
        {
            if (signer.SignerIdentifier.MatchesCertificate(certificate))
            {
                return certificate;
            }
        }

        return null;
    }

    private static void Decode(Action decode)
    {
        try
        {
            decode();
        }
        catch (Exception ex) when (IsCmsException(ex))
        {
            throw new InvalidEmailDataException("The S/MIME content is not valid CMS data.", ex);
        }
    }

    /// <summary>Returns whether an exception is the one of a malformed CMS content, or of an algorithm that .NET does not support: it does not wrap all of them in a <see cref="CryptographicException"/>.</summary>
    private static bool IsCmsException(Exception exception) => exception is CryptographicException or ArgumentException or NotSupportedException or AsnContentException;

    /// <summary>Returns the bytes of an entity as it is written.</summary>
    private static byte[] Serialize(MimeEntity entity)
    {
        using var stream = new MemoryStream();
        entity.WriteTo(stream);
        return stream.ToArray();
    }

    private static byte[] Canonicalize(byte[] data)
    {
        var result = new List<byte>(data.Length + (data.Length / 32));
        for (var i = 0; i < data.Length; i++)
        {
            if (data[i] == '\n' && (i == 0 || data[i - 1] != '\r'))
            {
                result.Add((byte)'\r');
            }

            result.Add(data[i]);
        }

        return [.. result];
    }
}
