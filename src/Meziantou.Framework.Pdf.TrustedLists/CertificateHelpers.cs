using System.Formats.Asn1;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using Meziantou.Framework.Pdf.Signing;

namespace Meziantou.Framework.Pdf.TrustedLists;

/// <summary>The reading of the parts of a certificate that the trusted lists identify and check.</summary>
internal static class CertificateHelpers
{
    private const string CertificatePoliciesOid = "2.5.29.32";
    private const string TimeStampingOid = "1.3.6.1.5.5.7.3.8";

    /// <summary>
    /// Reads the policies of a certificate (RFC 5280, 4.2.1.4): the object identifiers of its <c>certificatePolicies</c>
    /// extension, which .NET does not decode (it has no type for this extension).
    /// </summary>
    /// <param name="certificate">The certificate.</param>
    /// <param name="policies">The policies, or <see langword="null"/> when the certificate has no such extension.</param>
    /// <returns><see langword="false"/> when the extension cannot be read.</returns>
    public static bool TryGetPolicies(X509Certificate2 certificate, out HashSet<string>? policies)
    {
        policies = null;
        try
        {
            if (X509CertificateReader.GetExtensions(certificate)[CertificatePoliciesOid] is not { } extension)
                return true;

            var result = new HashSet<string>(StringComparer.Ordinal);
            var reader = new AsnReader(extension.RawData, AsnEncodingRules.DER).ReadSequence();
            while (reader.HasData)
            {
                var information = reader.ReadSequence();
                result.Add(information.ReadObjectIdentifier());
            }

            policies = result;
            return true;
        }
        catch (Exception ex) when (ex is AsnContentException or CryptographicException)
        {
            return false;
        }
    }

    /// <summary>Reads the key usages of a certificate.</summary>
    /// <param name="certificate">The certificate.</param>
    /// <param name="usages">The key usages, or <see langword="null"/> when the certificate has no such extension.</param>
    /// <returns><see langword="false"/> when the extension cannot be read.</returns>
    public static bool TryGetKeyUsages(X509Certificate2 certificate, out X509KeyUsageFlags? usages)
    {
        usages = null;
        try
        {
            // .NET decodes the extension when its usages are read
            usages = X509CertificateReader.GetExtensions(certificate).OfType<X509KeyUsageExtension>().FirstOrDefault()?.KeyUsages;
            return true;
        }
        catch (CryptographicException)
        {
            return false;
        }
    }

    /// <summary>Whether a certificate is the one of a time stamp authority: it has the <c>id-kp-timeStamping</c> extended key usage, which RFC 3161 (2.3) requires.</summary>
    public static bool IsTimestampAuthority(X509Certificate2 certificate)
    {
        try
        {
            return X509CertificateReader.GetExtensions(certificate).OfType<X509EnhancedKeyUsageExtension>().Any(extension => extension.EnhancedKeyUsages.Cast<Oid>().Any(oid => oid.Value == TimeStampingOid));
        }
        catch (CryptographicException)
        {
            // An extension that cannot be read does not give the usage
            return false;
        }
    }

    /// <summary>The identifier of the key of a certificate: its <c>subjectKeyIdentifier</c> extension, else the SHA-1 digest of its key (RFC 5280, 4.2.1.2).</summary>
    public static ReadOnlyMemory<byte> GetKeyIdentifier(X509Certificate2 certificate)
    {
        try
        {
            if (X509CertificateReader.GetExtensions(certificate).OfType<X509SubjectKeyIdentifierExtension>().FirstOrDefault() is { } extension)
                return extension.SubjectKeyIdentifierBytes;
        }
        catch (CryptographicException)
        {
            // An extension that cannot be read gives no identifier
        }

        return new X509SubjectKeyIdentifierExtension(certificate.PublicKey, critical: false).SubjectKeyIdentifierBytes;
    }

    /// <summary>Whether two certificates have the same name and the same key: they represent the same identity of a service (ETSI TS 119 612, 5.5.3).</summary>
    /// <remarks>The parts of the keys are compared as they are encoded: .NET throws when it encodes the key of some malformed certificates.</remarks>
    public static bool HaveSameIdentity(X509Certificate2 first, X509Certificate2 second)
    {
        if (first.RawDataMemory.Span.SequenceEqual(second.RawDataMemory.Span))
            return true;

        return first.SubjectName.RawData.AsSpan().SequenceEqual(second.SubjectName.RawData)
            && first.GetPublicKey().AsSpan().SequenceEqual(second.GetPublicKey())
            && first.GetKeyAlgorithm() == second.GetKeyAlgorithm()
            && first.GetKeyAlgorithmParameters().AsSpan().SequenceEqual(second.GetKeyAlgorithmParameters());
    }
}
