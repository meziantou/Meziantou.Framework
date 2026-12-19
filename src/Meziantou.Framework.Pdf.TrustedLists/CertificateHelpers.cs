using System.Formats.Asn1;
using System.Security.Cryptography.X509Certificates;

namespace Meziantou.Framework.Pdf.TrustedLists;

/// <summary>The reading of the parts of a certificate that the qualifications of the trusted lists check and that .NET does not decode.</summary>
internal static class CertificateHelpers
{
    private const string CertificatePoliciesOid = "2.5.29.32";

    /// <summary>
    /// The policies of a certificate (RFC 5280, 4.2.1.4): the object identifiers of its <c>certificatePolicies</c>
    /// extension, which .NET does not decode (it has no type for this extension).
    /// </summary>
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
}
