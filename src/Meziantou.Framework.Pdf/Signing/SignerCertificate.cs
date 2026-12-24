using System.Runtime.InteropServices;
using System.Security.Cryptography.X509Certificates;

namespace Meziantou.Framework.Pdf.Signing;

/// <summary>The certificate of a signer or of a time stamp authority, and the time its chain is checked at: <see langword="null"/> when no time stamp gives it.</summary>
[StructLayout(LayoutKind.Auto)]
internal readonly record struct SignerCertificate(X509Certificate2 Certificate, DateTimeOffset? Time);
