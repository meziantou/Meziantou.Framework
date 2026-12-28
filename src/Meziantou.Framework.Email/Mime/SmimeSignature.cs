using System.Formats.Asn1;
using System.Globalization;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;

namespace Meziantou.Framework.Email;

/// <summary>The signature of a signer of an S/MIME entity, and the result of its verification.</summary>
public sealed class SmimeSignature
{
    private const string SubjectAlternativeNameOid = "2.5.29.17";
    private const string EmailAddressOid = "1.2.840.113549.1.9.1";

    internal SmimeSignature(X509Certificate2? certificate, DateTimeOffset? signingTime, string? digestAlgorithm, string? signatureAlgorithm, string? error)
    {
        Certificate = certificate;
        SigningTime = signingTime;
        DigestAlgorithm = digestAlgorithm;
        Error = error;
        WeakAlgorithms = GetWeakAlgorithms(digestAlgorithm, signatureAlgorithm, certificate);
    }

    /// <summary>Gets the certificate of the signer, or <see langword="null"/> when the signature does not include it and it is not in the store given to the verification.</summary>
    public X509Certificate2? Certificate { get; }

    /// <summary>Gets the date and time the signer says the content was signed (the signing time attribute), or <see langword="null"/>.</summary>
    public DateTimeOffset? SigningTime { get; }

    /// <summary>Gets the identifier (OID) of the digest algorithm of the signature, such as <c>2.16.840.1.101.3.4.2.1</c> for SHA-256.</summary>
    public string? DigestAlgorithm { get; }

    /// <summary>
    /// Gets the weak algorithms of the signature: the MD5 and SHA-1 digests, the RSA keys of fewer than 2048 bits and the elliptic
    /// curve keys of fewer than 256 bits. A signature with a weak algorithm can be valid, but somebody else may be able to make one
    /// for another content.
    /// </summary>
    public IReadOnlyList<string> WeakAlgorithms { get; }

    /// <summary>Gets a value indicating whether the signature uses a weak algorithm (<see cref="WeakAlgorithms"/>).</summary>
    public bool HasWeakAlgorithms => WeakAlgorithms.Count > 0;

    /// <summary>
    /// Gets the email addresses of the certificate of the signer: the ones of its subject alternative name, then the ones of its
    /// subject. It is empty when the certificate is not known or has no address.
    /// </summary>
    public IReadOnlyList<string> EmailAddresses => field ??= Certificate is null ? [] : GetEmailAddresses(Certificate);

    /// <summary>
    /// Returns whether the certificate of the signer has an address, such as the one of the From header of the message. The
    /// signature does not cover the headers: when the address does not match, the message says it is from somebody else than the
    /// signer ([RFC 8550] 3).
    /// </summary>
    /// <param name="address">The address.</param>
    /// <returns><see langword="true"/> when an address of the certificate is the address, ignoring case; <see langword="false"/> when none is, or when the certificate has no address.</returns>
    public bool MatchesAddress(MailboxAddress address)
    {
        ArgumentNullException.ThrowIfNull(address);
        return EmailAddresses.Contains(address.Address, StringComparer.OrdinalIgnoreCase);
    }

    /// <summary>
    /// Gets whether the signature is valid: the content was not modified since it was signed with the key of the certificate and,
    /// when the verification checks it, the certificate is trusted, valid and allowed to sign emails. It does not tell that the
    /// signer is the sender of the message: see <see cref="MatchesAddress"/>.
    /// </summary>
    public bool IsValid => Error is null;

    /// <summary>Gets the reason the signature is not valid, or <see langword="null"/> when it is valid.</summary>
    public string? Error { get; }

    private static List<string> GetWeakAlgorithms(string? digestAlgorithm, string? signatureAlgorithm, X509Certificate2? certificate)
    {
        var result = new List<string>();
        switch (digestAlgorithm)
        {
            case "1.2.840.113549.2.5":
                result.Add("MD5 digest");
                break;
            case "1.3.14.3.2.26":
                result.Add("SHA-1 digest");
                break;
        }

        switch (signatureAlgorithm)
        {
            // md5WithRSAEncryption
            case "1.2.840.113549.1.1.4":
                result.Add("MD5 signature algorithm");
                break;

            // sha1WithRSAEncryption, ecdsa-with-SHA1, dsa-with-sha1
            case "1.2.840.113549.1.1.5" or "1.2.840.10045.4.1" or "1.2.840.10040.4.3":
                result.Add("SHA-1 signature algorithm");
                break;
        }

        try
        {
            using var rsa = certificate?.GetRSAPublicKey();
            if (rsa?.KeySize < 2048)
            {
                result.Add(string.Create(CultureInfo.InvariantCulture, $"RSA key of {rsa.KeySize} bits"));
            }

            using var ecdsa = certificate?.GetECDsaPublicKey();
            if (ecdsa?.KeySize < 256)
            {
                result.Add(string.Create(CultureInfo.InvariantCulture, $"Elliptic curve key of {ecdsa.KeySize} bits"));
            }
        }
        catch (Exception ex) when (ex is CryptographicException or ArgumentException or NotSupportedException or AsnContentException)
        {
            // The key of a malformed certificate cannot be read
        }

        return result;
    }

    private static List<string> GetEmailAddresses(X509Certificate2 certificate)
    {
        var result = new List<string>();
        foreach (var extension in certificate.Extensions)
        {
            if (extension.Oid?.Value == SubjectAlternativeNameOid)
            {
                TryRead(extension.RawData, AddAlternativeNames);
            }
        }

        TryRead(certificate.SubjectName.RawData, AddSubjectAddresses);
        return result;

        void Add(string address)
        {
            if (address.Length > 0 && !result.Contains(address, StringComparer.OrdinalIgnoreCase))
            {
                result.Add(address);
            }
        }

        static void TryRead(byte[] data, Action<AsnReader> read)
        {
            try
            {
                read(new AsnReader(data, AsnEncodingRules.DER));
            }
            catch (AsnContentException)
            {
                // A malformed name has no other address
            }
        }

        // GeneralNames ::= SEQUENCE OF GeneralName, whose rfc822Name is [1] IA5String (RFC 5280, section 4.2.1.6)
        void AddAlternativeNames(AsnReader reader)
        {
            var emailTag = new Asn1Tag(TagClass.ContextSpecific, 1);
            var names = reader.ReadSequence();
            while (names.HasData)
            {
                if (names.PeekTag().HasSameClassAndValue(emailTag))
                {
                    Add(names.ReadCharacterString(UniversalTagNumber.IA5String, emailTag));
                }
                else
                {
                    names.ReadEncodedValue();
                }
            }
        }

        // Name ::= SEQUENCE OF SET OF SEQUENCE { type OBJECT IDENTIFIER, value ANY } (RFC 5280, section 4.1.2.4)
        void AddSubjectAddresses(AsnReader reader)
        {
            var name = reader.ReadSequence();
            while (name.HasData)
            {
                var attributes = name.ReadSetOf(skipSortOrderValidation: true);
                while (attributes.HasData)
                {
                    var attribute = attributes.ReadSequence();
                    var type = attribute.ReadObjectIdentifier();
                    var tag = attribute.PeekTag();
                    if (type == EmailAddressOid && tag.TagClass == TagClass.Universal && (UniversalTagNumber)tag.TagValue is UniversalTagNumber.IA5String or UniversalTagNumber.UTF8String or UniversalTagNumber.PrintableString)
                    {
                        Add(attribute.ReadCharacterString((UniversalTagNumber)tag.TagValue));
                    }
                }
            }
        }
    }
}
