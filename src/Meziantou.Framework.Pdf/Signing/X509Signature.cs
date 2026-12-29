using System.Formats.Asn1;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;

namespace Meziantou.Framework.Pdf.Signing;

/// <summary>
/// Checks the signatures of X.509 structures (certificates, revocation lists, OCSP responses) with the public key of a
/// certificate, which .NET does only while it builds a chain.
/// </summary>
/// <remarks>Meziantou.Framework.Pdf.TrustedLists compiles this file too: it must only depend on the types of .NET.</remarks>
internal static class X509Signature
{
    public const string Sha1Oid = "1.3.14.3.2.26";
    public const string Sha256Oid = "2.16.840.1.101.3.4.2.1";
    public const string Sha384Oid = "2.16.840.1.101.3.4.2.2";
    public const string Sha512Oid = "2.16.840.1.101.3.4.2.3";
    public const string Mgf1Oid = "1.2.840.113549.1.1.8";
    public const string RsaPssOid = "1.2.840.113549.1.1.10";

    /// <summary>Whether a certificate is issued by another: its issuer is the subject of the other, and the key of the other verifies its signature (RFC 5280, 4.1).</summary>
    public static bool IsIssuedBy(X509Certificate2 certificate, X509Certificate2 issuer)
        => certificate.IssuerName.RawData.AsSpan().SequenceEqual(issuer.SubjectName.RawData) && IsSignedBy(certificate, issuer);

    /// <summary>Whether the signature of a certificate is valid for the key of another (RFC 5280, 4.1).</summary>
    public static bool IsSignedBy(X509Certificate2 certificate, X509Certificate2 issuer)
    {
        try
        {
            var reader = new AsnReader(certificate.RawData, AsnEncodingRules.DER).ReadSequence();
            var signed = reader.ReadEncodedValue();
            var algorithmReader = reader.ReadSequence();
            var algorithm = algorithmReader.ReadObjectIdentifier();
            ReadOnlyMemory<byte>? parameters = algorithmReader.HasData ? algorithmReader.ReadEncodedValue() : null;
            algorithmReader.ThrowIfNotEmpty();

            // The signature value is a BIT STRING without unused bits
            var signature = reader.ReadBitString(out var unusedBits);
            if (unusedBits != 0)
                return false;

            return Verify(algorithm, parameters, issuer, signed.Span, signature);
        }
        catch (AsnContentException)
        {
            return false;
        }
    }

    /// <summary>
    /// Checks the signature of an X.509 structure (a certificate, a revocation list, an OCSP response) with the public key
    /// of a certificate: the algorithms of RFC 3279, RFC 4055 and RFC 5758. <see langword="false"/> for another algorithm.
    /// </summary>
    public static bool Verify(string algorithm, ReadOnlyMemory<byte>? parameters, X509Certificate2 signer, ReadOnlySpan<byte> data, ReadOnlySpan<byte> signature)
    {
        byte[]? digest = null;
        return Verify(algorithm, parameters, signer, data, signature, ref digest);
    }

    /// <summary>
    /// Checks the signature of an X.509 structure as <see cref="Verify(string, ReadOnlyMemory{byte}?, X509Certificate2, ReadOnlySpan{byte}, ReadOnlySpan{byte})"/>
    /// does, and keeps the digest of its data: checking it with another certificate does not hash the data again.
    /// </summary>
    public static bool Verify(string algorithm, ReadOnlyMemory<byte>? parameters, X509Certificate2 signer, ReadOnlySpan<byte> data, ReadOnlySpan<byte> signature, ref byte[]? digest)
    {
        var hash = algorithm switch
        {
            "1.2.840.113549.1.1.5" or "1.2.840.10045.4.1" => HashAlgorithmName.SHA1,
            "1.2.840.113549.1.1.11" or "1.2.840.10045.4.3.2" => HashAlgorithmName.SHA256,
            "1.2.840.113549.1.1.12" or "1.2.840.10045.4.3.3" => HashAlgorithmName.SHA384,
            "1.2.840.113549.1.1.13" or "1.2.840.10045.4.3.4" => HashAlgorithmName.SHA512,
            RsaPssOid => ReadPssHashAlgorithm(parameters),
            _ => (HashAlgorithmName?)null,
        };
        if (hash is not { } hashAlgorithm)
            return false;

        try
        {
            if (algorithm.StartsWith("1.2.840.10045.", StringComparison.Ordinal))
            {
                using var ecdsa = OpenECDsaPublicKey(signer);
                if (ecdsa is null)
                    return false;

                digest ??= CryptographicOperations.HashData(hashAlgorithm, data);
                return ecdsa.VerifyHash(digest, signature, DSASignatureFormat.Rfc3279DerSequence);
            }

            using var rsa = OpenRSAPublicKey(signer);
            if (rsa is null)
                return false;

            digest ??= CryptographicOperations.HashData(hashAlgorithm, data);
            return rsa.VerifyHash(digest, signature, hashAlgorithm, algorithm == RsaPssOid ? RSASignaturePadding.Pss : RSASignaturePadding.Pkcs1);
        }
        catch (CryptographicException)
        {
            return false;
        }
    }

    /// <summary>Opens the RSA public key of a certificate; <see langword="null"/> when its key is not an RSA key.</summary>
    /// <exception cref="CryptographicException">The key is malformed.</exception>
    public static RSA? OpenRSAPublicKey(X509Certificate2 certificate) => OpenPublicKey(certificate, RSACertificateExtensions.GetRSAPublicKey);

    /// <summary>Opens the ECDSA public key of a certificate; <see langword="null"/> when its key is not an ECDSA key.</summary>
    /// <exception cref="CryptographicException">The key is malformed.</exception>
    public static ECDsa? OpenECDsaPublicKey(X509Certificate2 certificate) => OpenPublicKey(certificate, ECDsaCertificateExtensions.GetECDsaPublicKey);

    private static T? OpenPublicKey<T>(X509Certificate2 certificate, Func<X509Certificate2, T?> open)
        where T : AsymmetricAlgorithm
    {
        try
        {
            return open(certificate);
        }
        catch (ArgumentException ex)
        {
            // macOS opens some malformed keys as an invalid handle, which .NET reports as an invalid argument
            throw new CryptographicException("The public key of the certificate cannot be opened", ex);
        }
    }

    /// <summary>
    /// The hash algorithm of RSASSA-PSS parameters (RFC 4055, 3.1), or <see langword="null"/> when they are missing or
    /// cannot be checked with <see cref="RSASignaturePadding.Pss"/>: another mask generation, salt length or trailer.
    /// </summary>
    public static HashAlgorithmName? ReadPssHashAlgorithm(ReadOnlyMemory<byte>? parameters)
    {
        if (parameters is not { } value)
            return null;

        try
        {
            // RSASSA-PSS-params (RFC 4055, 3.1): the defaults are SHA-1, MGF1 with SHA-1, a salt of 20 bytes, trailer 1
            var reader = new AsnReader(value, AsnEncodingRules.BER).ReadSequence();
            var hash = Sha1Oid;
            var mask = Sha1Oid;
            var saltLength = 20;
            if (reader.HasData && reader.PeekTag().HasSameClassAndValue(new Asn1Tag(TagClass.ContextSpecific, 0)))
            {
                hash = reader.ReadSequence(new Asn1Tag(TagClass.ContextSpecific, 0)).ReadSequence().ReadObjectIdentifier();
            }

            if (reader.HasData && reader.PeekTag().HasSameClassAndValue(new Asn1Tag(TagClass.ContextSpecific, 1)))
            {
                var generator = reader.ReadSequence(new Asn1Tag(TagClass.ContextSpecific, 1)).ReadSequence();
                if (generator.ReadObjectIdentifier() != Mgf1Oid)
                    return null;

                mask = generator.ReadSequence().ReadObjectIdentifier();
            }

            if (reader.HasData && reader.PeekTag().HasSameClassAndValue(new Asn1Tag(TagClass.ContextSpecific, 2)))
            {
                if (!reader.ReadSequence(new Asn1Tag(TagClass.ContextSpecific, 2)).TryReadInt32(out saltLength))
                    return null;
            }

            if (reader.HasData && reader.PeekTag().HasSameClassAndValue(new Asn1Tag(TagClass.ContextSpecific, 3)))
            {
                if (!reader.ReadSequence(new Asn1Tag(TagClass.ContextSpecific, 3)).TryReadInt32(out var trailer) || trailer != 1)
                    return null;
            }

            // RSASignaturePadding.Pss uses MGF1 with the same hash, and a salt of the length of the hash
            if (mask != hash || GetHashAlgorithm(hash) is not { } algorithm || saltLength != GetHashLength(algorithm))
                return null;

            return algorithm;
        }
        catch (AsnContentException)
        {
            return null;
        }
    }

    /// <summary>Gets the hash algorithm of an object identifier, or <see langword="null"/> when it is not supported.</summary>
    public static HashAlgorithmName? GetHashAlgorithm(string? oid) => oid switch
    {
        Sha1Oid => HashAlgorithmName.SHA1,
        Sha256Oid => HashAlgorithmName.SHA256,
        Sha384Oid => HashAlgorithmName.SHA384,
        Sha512Oid => HashAlgorithmName.SHA512,
        _ => null,
    };

    /// <summary>The length in bytes of the digest of a hash algorithm.</summary>
    public static int GetHashLength(HashAlgorithmName algorithm) => algorithm.Name switch
    {
        "SHA1" => 20,
        "SHA384" => 48,
        "SHA512" => 64,
        _ => 32,
    };
}
