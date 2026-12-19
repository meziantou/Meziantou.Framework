using System.Xml.Linq;

namespace Meziantou.Framework.Pdf.TrustedLists;

/// <summary>A qualification element of a trust service (ETSI TS 119 612, 5.5.9.2): its qualifiers apply to the certificates its criteria match.</summary>
internal sealed record TrustServiceQualification(List<string> Qualifiers, XElement? Criteria);
