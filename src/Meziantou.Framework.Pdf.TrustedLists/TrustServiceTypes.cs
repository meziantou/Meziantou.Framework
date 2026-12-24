namespace Meziantou.Framework.Pdf.TrustedLists;

/// <summary>The kinds of the types of the trust services (ETSI TS 119 612, 5.5.1).</summary>
internal static class TrustServiceTypes
{
    private const string Prefix = "http://uri.etsi.org/TrstSvc/Svctype/";

    /// <summary>Whether the services of a type issue certificates.</summary>
    public static bool IsCertificateAuthority(string type) => type.StartsWith(Prefix + "CA/", StringComparison.Ordinal) || type == Prefix + "NationalRootCA-QC";

    /// <summary>Whether the services of a type issue time stamps.</summary>
    public static bool IsTimestampAuthority(string type) => type == Prefix + "TSA" || type.StartsWith(Prefix + "TSA/", StringComparison.Ordinal);
}
