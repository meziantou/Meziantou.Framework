using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using Meziantou.DnsProxy;

namespace Meziantou.Framework.DnsProxy.Tests;

public sealed class ServerCertificateTests
{
    private const string Password = "password";

    [Fact]
    public async Task Load_KeepsTheIntermediateCertificates()
    {
        await using var directory = TemporaryDirectory.Create();
        using var root = CreateCertificate("Root", issuer: null, isAuthority: true);
        using var intermediate = CreateCertificate("Intermediate", root, isAuthority: true);
        using var leaf = CreateCertificate("dns.example.com", intermediate, isAuthority: false);
        using var publicIntermediate = X509CertificateLoader.LoadCertificate(intermediate.RawData);

        // The order of the certificates in the file does not matter
        var path = WritePfx(directory, publicIntermediate, leaf);
        using var certificate = ServerCertificate.Load(path, Password);

        Assert.True(certificate.Certificate.HasPrivateKey);
        Assert.Equal(leaf.Thumbprint, certificate.Certificate.Thumbprint);
        Assert.Equal([intermediate.Thumbprint], certificate.AdditionalCertificates.Select(item => item.Thumbprint));
    }

    [Fact]
    public async Task Load_ServerCertificateIsNotTheAuthority_WhenTheFileHasBothKeys()
    {
        await using var directory = TemporaryDirectory.Create();
        using var root = CreateCertificate("Root", issuer: null, isAuthority: true);
        using var leaf = CreateCertificate("dns.example.com", root, isAuthority: false);

        using var certificate = ServerCertificate.Load(WritePfx(directory, root, leaf), Password);

        Assert.Equal(leaf.Thumbprint, certificate.Certificate.Thumbprint);
        Assert.Equal([root.Thumbprint], certificate.AdditionalCertificates.Select(item => item.Thumbprint));
    }

    [Fact]
    public async Task Load_SingleCertificate()
    {
        await using var directory = TemporaryDirectory.Create();
        using var selfSigned = CreateCertificate("dns.example.com", issuer: null, isAuthority: true);

        using var certificate = ServerCertificate.Load(WritePfx(directory, selfSigned), Password);

        Assert.Equal(selfSigned.Thumbprint, certificate.Certificate.Thumbprint);
        Assert.Empty(certificate.AdditionalCertificates);
    }

    [Fact]
    public async Task Load_InvalidFile_ReportsThePath()
    {
        await using var directory = TemporaryDirectory.Create();
        using var root = CreateCertificate("Root", issuer: null, isAuthority: true);
        using var publicRoot = X509CertificateLoader.LoadCertificate(root.RawData);

        var withoutKey = WritePfx(directory, publicRoot);
        Assert.Contains("does not contain a certificate with its private key", Assert.Throws<InvalidOperationException>(() => ServerCertificate.Load(withoutKey, Password)).Message);
        Assert.Contains(withoutKey, Assert.Throws<InvalidOperationException>(() => ServerCertificate.Load(withoutKey, "invalid")).Message);

        var missing = directory.GetFullPath("missing.pfx");
        Assert.Contains(missing, Assert.Throws<InvalidOperationException>(() => ServerCertificate.Load(missing, Password)).Message);
    }

    private static string WritePfx(TemporaryDirectory directory, params X509Certificate2[] certificates)
    {
        var path = directory.GetFullPath("certificate.pfx");
        File.WriteAllBytes(path, new X509Certificate2Collection(certificates).Export(X509ContentType.Pkcs12, Password)!);
        return path;
    }

    private static X509Certificate2 CreateCertificate(string name, X509Certificate2? issuer, bool isAuthority)
    {
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var request = new CertificateRequest($"CN={name}", key, HashAlgorithmName.SHA256);
        request.CertificateExtensions.Add(new X509BasicConstraintsExtension(isAuthority, hasPathLengthConstraint: false, pathLengthConstraint: 0, critical: true));

        var notBefore = DateTimeOffset.UtcNow.AddDays(-1);
        if (issuer is null)
            return request.CreateSelfSigned(notBefore, notBefore.AddDays(30));

        using var certificate = request.Create(issuer, new DateTimeOffset(issuer.NotBefore), new DateTimeOffset(issuer.NotAfter), RandomNumberGenerator.GetBytes(8));
        return certificate.CopyWithPrivateKey(key);
    }
}
