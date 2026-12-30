using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;

namespace Meziantou.Framework.Pdf.Signing;

/// <summary>Reads the certificates of the documents and of the lists, which can be malformed, the same way on all the systems.</summary>
/// <remarks>Meziantou.Framework.Pdf.TrustedLists compiles this file too: it must only depend on the types of .NET.</remarks>
internal static class X509CertificateReader
{
    /// <summary>
    /// Loads a certificate that a document or a list gives. The systems decode a malformed one at different times: OpenSSL when
    /// it is loaded, macOS when it is first used, and Windows reads its extensions when they are first used.
    /// </summary>
    /// <exception cref="CryptographicException">The certificate, or one of its extensions, cannot be read.</exception>
    public static X509Certificate2 Load(ReadOnlySpan<byte> data)
    {
        var certificate = X509CertificateLoader.LoadCertificate(data);
        try
        {
            EnsureReadable(certificate);
            return certificate;
        }
        catch
        {
            certificate.Dispose();
            throw;
        }
    }

    /// <summary>Reads what a system decodes when a certificate is first used.</summary>
    /// <exception cref="CryptographicException">The certificate, or one of its extensions, cannot be read.</exception>
    public static void EnsureReadable(X509Certificate2 certificate)
    {
        _ = certificate.RawDataMemory;
        _ = GetExtensions(certificate);
    }

    /// <summary>Gets the extensions of a certificate.</summary>
    /// <exception cref="CryptographicException">The extensions cannot be read.</exception>
    public static X509ExtensionCollection GetExtensions(X509Certificate2 certificate)
    {
        try
        {
            return certificate.Extensions;
        }
        catch (ArgumentException ex)
        {
            // Windows gives no identifier to an extension whose object identifier is malformed, which .NET reports as an invalid argument
            throw new CryptographicException("The extensions of the certificate cannot be read", ex);
        }
    }
}
