namespace Meziantou.Framework.Pdf.TrustedLists;

/// <summary>What a trust service says of a certificate at a time.</summary>
/// <param name="State">The state of the service at the time.</param>
/// <param name="Qualifiers">The qualifiers of the service that apply to the certificate.</param>
/// <param name="IsGranted">Whether the service is granted.</param>
/// <param name="CanQualify">Whether the service is of a type and a usage that qualify such a certificate, whatever its status and its qualifiers.</param>
/// <param name="IsQualified">Whether the service qualifies the certificate at the time.</param>
internal sealed record TrustServiceEvaluation(TrustServiceState State, List<string> Qualifiers, bool IsGranted, bool CanQualify, bool IsQualified);
