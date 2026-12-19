using System.Formats.Asn1;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;

namespace Meziantou.Framework.Pdf.TrustedLists;

/// <summary>The checks of the certificates the trusted lists need: the signature of a certificate by its issuer, its policies and its key usages.</summary>
internal static class CertificateHelpers
{
    private const string CertificatePoliciesOid = "2.5.29.32";
    private const string RsaPssOid = "1.2.840.113549.1.1.10";

    /// <summary>Whether a certificate is issued by another: its issuer is the subject of the other, and the key of the other verifies its signature (RFC 5280, 4.1).</summary>
    public static bool IsIssuedBy(X509Certificate2 certificate, X509Certificate2 issuer)
    {
        if (!certificate.IssuerName.RawData.AsSpan().SequenceEqual(issuer.SubjectName.RawData))
            return false;

        try
        {
            var reader = new AsnReader(certificate.RawData, AsnEncodingRules.DER).ReadSequence();
            var signed = reader.ReadEncodedValue();
            var algorithmReader = reader.ReadSequence();
            var algorithm = algorithmReader.ReadObjectIdentifier();
            ReadOnlyMemory<byte>? parameters = algorithmReader.HasData ? algorithmReader.ReadEncodedValue() : null;
            var signature = reader.ReadBitString(out _);
            var hashAlgorithm = algorithm switch
            {
                "1.2.840.113549.1.1.5" or "1.2.840.10045.4.1" => HashAlgorithmName.SHA1,
                "1.2.840.113549.1.1.11" or "1.2.840.10045.4.3.2" => HashAlgorithmName.SHA256,
                "1.2.840.113549.1.1.12" or "1.2.840.10045.4.3.3" => HashAlgorithmName.SHA384,
                "1.2.840.113549.1.1.13" or "1.2.840.10045.4.3.4" => HashAlgorithmName.SHA512,
                RsaPssOid => ReadPssHashAlgorithm(parameters),
                _ => (HashAlgorithmName?)null,
            };
            if (hashAlgorithm is not { } hash)
                return false;

            if (algorithm.StartsWith("1.2.840.10045.", StringComparison.Ordinal))
            {
                using var ecdsa = issuer.GetECDsaPublicKey();
                return ecdsa?.VerifyData(signed.Span, signature, hash, DSASignatureFormat.Rfc3279DerSequence) ?? false;
            }

            using var rsa = issuer.GetRSAPublicKey();
            return rsa?.VerifyData(signed.Span, signature, hash, algorithm == RsaPssOid ? RSASignaturePadding.Pss : RSASignaturePadding.Pkcs1) ?? false;
        }
        catch (Exception ex) when (ex is AsnContentException or CryptographicException)
        {
            return false;
        }
    }

    /// <summary>The policies of a certificate (RFC 5280, 4.2.1.4): the object identifiers of its <c>certificatePolicies</c> extension.</summary>
    public static HashSet<string> GetPolicies(X509Certificate2 certificate)
    {
        var result = new HashSet<string>(StringComparer.Ordinal);
        if (certificate.Extensions[CertificatePoliciesOid] is not { } extension)
            return result;

        try
        {
            var policies = new AsnReader(extension.RawData, AsnEncodingRules.DER).ReadSequence();
            while (policies.HasData)
            {
                var information = policies.ReadSequence();
                result.Add(information.ReadObjectIdentifier());
            }
        }
        catch (AsnContentException)
        {
        }

        return result;
    }

    /// <summary>The key usages of a certificate, or <see langword="null"/> when it has no <c>keyUsage</c> extension.</summary>
    public static X509KeyUsageFlags? GetKeyUsages(X509Certificate2 certificate)
    {
        foreach (var extension in certificate.Extensions)
        {
            if (extension is X509KeyUsageExtension usage)
                return usage.KeyUsages;
        }

        return null;
    }

    private static HashAlgorithmName? ReadPssHashAlgorithm(ReadOnlyMemory<byte>? parameters)
    {
        // RSASSA-PSS-params: hashAlgorithm [0] is SHA-1 when it is missing (RFC 4055, 3.1)
        if (parameters is not { } value)
            return HashAlgorithmName.SHA1;

        var sequence = new AsnReader(value, AsnEncodingRules.DER).ReadSequence();
        if (!sequence.HasData || !sequence.PeekTag().HasSameClassAndValue(new Asn1Tag(TagClass.ContextSpecific, 0)))
            return HashAlgorithmName.SHA1;

        var hash = sequence.ReadSequence(new Asn1Tag(TagClass.ContextSpecific, 0)).ReadSequence().ReadObjectIdentifier();
        return hash switch
        {
            "1.3.14.3.2.26" => HashAlgorithmName.SHA1,
            "2.16.840.1.101.3.4.2.1" => HashAlgorithmName.SHA256,
            "2.16.840.1.101.3.4.2.2" => HashAlgorithmName.SHA384,
            "2.16.840.1.101.3.4.2.3" => HashAlgorithmName.SHA512,
            _ => null,
        };
    }
}
