using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;

namespace Meziantou.DnsProxy;

/// <summary>The certificate of the secure listeners, with the certificates of its chain that the listeners send to the clients.</summary>
internal sealed class ServerCertificate : IDisposable
{
    private ServerCertificate(X509Certificate2 certificate, X509Certificate2Collection additionalCertificates)
    {
        Certificate = certificate;
        AdditionalCertificates = additionalCertificates;
    }

    /// <summary>The certificate of the server, with its private key.</summary>
    public X509Certificate2 Certificate { get; }

    /// <summary>The other certificates of the file, such as the ones of the intermediate authorities.</summary>
    public X509Certificate2Collection AdditionalCertificates { get; }

    /// <summary>Loads a PFX (PKCS#12) file. The certificate of the server is the one that has a private key.</summary>
    /// <exception cref="InvalidOperationException">The file cannot be read, or does not contain a certificate with its private key.</exception>
    public static ServerCertificate Load(string path, string? password)
    {
        X509Certificate2Collection certificates;
        try
        {
            certificates = X509CertificateLoader.LoadPkcs12CollectionFromFile(path, password);
        }
        catch (Exception ex) when (ex is CryptographicException or IOException or UnauthorizedAccessException)
        {
            throw new InvalidOperationException($"The certificate file '{path}' (DnsProxy:CertificatePath) cannot be loaded: {ex.Message}", ex);
        }

        // A file can hold the keys of several certificates, such as the ones of a test authority: the server certificate is the
        // one that is not an authority
        var certificate = certificates.FirstOrDefault(certificate => certificate.HasPrivateKey && !IsAuthority(certificate))
            ?? certificates.FirstOrDefault(certificate => certificate.HasPrivateKey);
        if (certificate is null)
        {
            DisposeAll(certificates);
            throw new InvalidOperationException($"The certificate file '{path}' (DnsProxy:CertificatePath) does not contain a certificate with its private key.");
        }

        certificates.Remove(certificate);
        return new ServerCertificate(certificate, certificates);
    }

    public void Dispose()
    {
        Certificate.Dispose();
        DisposeAll(AdditionalCertificates);
    }

    private static bool IsAuthority(X509Certificate2 certificate) => certificate.Extensions.OfType<X509BasicConstraintsExtension>().Any(extension => extension.CertificateAuthority);

    private static void DisposeAll(X509Certificate2Collection certificates)
    {
        foreach (var certificate in certificates)
        {
            certificate.Dispose();
        }
    }
}
