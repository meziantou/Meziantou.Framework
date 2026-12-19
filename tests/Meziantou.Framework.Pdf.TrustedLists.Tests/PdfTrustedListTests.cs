using System.Net;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Xml;
using Meziantou.Framework.Pdf.Signing;
using static Meziantou.Framework.Pdf.TrustedLists.TestTrustedListBuilder;

namespace Meziantou.Framework.Pdf.TrustedLists.Tests;

public sealed class PdfTrustedListTests
{
    private static readonly DateTimeOffset LongAgo = DateTimeOffset.UtcNow.AddYears(-1);

    [Fact]
    public void Example_Verify()
    {
        using var authority = CreateCertificate("Qualified CA", authority: true);
        using var listSigner = CreateCertificate("FR list signer", authority: false);
        using var listSignerCertificate = X509CertificateLoader.LoadCertificate(listSigner.RawData);
        using var signer = CreateSigner(authority, "Jane Doe");
        using var listFile = new MemoryStream(Sign(CreateList("FR", [new Service(authority, Granted, LongAgo) { AdditionalInformation = [ForeSignatures] }]), listSigner));
        var signedFile = SignDocument(signer, authority);

        #region PdfTrustedLists_Verify
        // The list of a territory, its signature checked with a certificate the list of trusted lists gives for it
        var trustedList = PdfTrustedLists.OpenSigned(listFile, [listSignerCertificate]);

        // The services of the list are trust anchors: the chain of the signer is built to the authority that issued it
        var verificationOptions = new PdfSignatureVerificationOptions();
        verificationOptions.TrustServiceProviders.Add(trustedList);
        var signature = PdfSignatureVerifier.Verify(signedFile, options: null, verificationOptions).Single();
        var isQualified = signature.IsValid && signature.IsTrusted == true && signature.TrustService?.IsQualified == true;
        #endregion

        Assert.True(isQualified, signature.ChainStatus.ToString());
        var service = signature.TrustService!;
        Assert.Equal("FR", service.Territory);
        Assert.Equal(QualifiedCa, service.ServiceType);
        Assert.Equal(Granted, service.Status);
        Assert.True(service.IsGranted);
        Assert.Equal("Test provider FR", service.ProviderName);
        Assert.Equal(authority.Thumbprint, Assert.Single(service.TrustAnchors).Thumbprint);

        Assert.Equal("FR", trustedList.Territory);
        Assert.Equal(1, trustedList.SequenceNumber);
        Assert.Equal("Test supervisory body FR", trustedList.SchemeOperatorName);
        Assert.Equal(new DateTimeOffset(2026, 7, 1, 0, 0, 0, TimeSpan.Zero), trustedList.NextUpdate);
        Assert.Equal(authority.Thumbprint, Assert.Single(Assert.Single(trustedList.Services).Certificates).Thumbprint);

        // Without the list, the signer is not trusted
        var untrusted = PdfSignatureVerifier.Verify(signedFile, options: null, new PdfSignatureVerificationOptions()).Single();
        Assert.False(untrusted.IsTrusted);
        Assert.Null(untrusted.TrustService);
    }

    [Fact]
    public async Task Example_OpenEu()
    {
        using var lotlSigner = CreateCertificate("EU list signer", authority: false);
        using var frSigner = CreateCertificate("FR list signer", authority: false);
        using var deSigner = CreateCertificate("DE list signer", authority: false);
        using var other = CreateCertificate("Other signer", authority: false);
        using var authority = CreateCertificate("Qualified CA", authority: true);
        using var server = new TestServer();
        var lotlUri = new Uri("https://lists.example.com/eu-lotl.xml");
        var frUri = new Uri("https://lists.example.com/fr.xml");
        var deUri = new Uri("https://lists.example.com/de.xml");
        server.Files[lotlUri] = Sign(CreateList("EU", [], [
            new Pointer("EU", lotlUri, lotlSigner),
            new Pointer("FR", frUri, frSigner),
            new Pointer("FR", new Uri("https://lists.example.com/fr.pdf"), frSigner, "application/pdf"),
            new Pointer("DE", deUri, deSigner),
        ]), lotlSigner);
        server.Files[frUri] = Sign(CreateList("FR", [new Service(authority, Granted, LongAgo)]), frSigner);
        server.Files[deUri] = Sign(CreateList("DE", [new Service(authority, Granted, LongAgo)]), other);
        using var httpClient = new HttpClient(server);
        var pinnedDigest = Convert.ToHexString(SHA256.HashData(lotlSigner.RawData));

        #region PdfTrustedLists_OpenEu
        // The certificates that sign the list of trusted lists are published in the Official Journal of the European Union
        var options = new PdfTrustedListOptions { ListOfTrustedListsUri = new Uri("https://lists.example.com/eu-lotl.xml") };
        options.ListOfTrustedListsSigningCertificateDigests.Add(pinnedDigest);
        var trustedLists = await PdfTrustedLists.OpenEuAsync(httpClient, options, XunitCancellationToken);

        // The lists are checked once, then saved: the application reads them back while they are up to date
        using var cache = new MemoryStream();
        trustedLists.Save(cache);
        cache.Position = 0;
        var cached = PdfTrustedListSet.Load(cache);
        #endregion

        Assert.Equal("EU", trustedLists.ListOfTrustedLists.Territory);
        Assert.Equal(["FR"], trustedLists.Lists.Select(list => list.Territory));
        var failure = Assert.Single(trustedLists.Failures);
        Assert.Equal("DE", failure.Territory);
        Assert.IsType<CryptographicException>(failure.Exception);
        Assert.Equal([lotlUri, frUri, deUri], server.Requests);

        Assert.Equal(["FR"], cached.Lists.Select(list => list.Territory));
        Assert.Equal(4, cached.ListOfTrustedLists.Pointers.Count);
        Assert.Empty(cached.Failures);

        using var signer = CreateSigner(authority, "Jane Doe");
        var status = cached.GetTrustService(signer, [], DateTimeOffset.UtcNow);
        Assert.NotNull(status);
        Assert.Equal("FR", status.Territory);
        Assert.True(status.IsQualified);

        // A filter of the territories
        server.Requests.Clear();
        var filtered = new PdfTrustedListOptions { ListOfTrustedListsUri = lotlUri };
        filtered.ListOfTrustedListsSigningCertificates.Add(lotlSigner);
        filtered.Territories.Add("de");
        var onlyDe = await PdfTrustedLists.OpenEuAsync(httpClient, filtered, XunitCancellationToken);
        Assert.Empty(onlyDe.Lists);
        Assert.Equal([lotlUri, deUri], server.Requests);
    }

    [Fact]
    public async Task TheListOfTrustedListsMustBeSignedWithAPinnedCertificate()
    {
        using var lotlSigner = CreateCertificate("EU list signer", authority: false);
        using var other = CreateCertificate("Other signer", authority: false);
        using var server = new TestServer();
        var lotlUri = new Uri("https://lists.example.com/eu-lotl.xml");
        server.Files[lotlUri] = Sign(CreateList("EU", []), lotlSigner);
        using var httpClient = new HttpClient(server);

        await Assert.ThrowsAsync<ArgumentException>(() => PdfTrustedLists.OpenEuAsync(httpClient, new PdfTrustedListOptions { ListOfTrustedListsUri = lotlUri }, XunitCancellationToken));

        var wrongPin = new PdfTrustedListOptions { ListOfTrustedListsUri = lotlUri };
        wrongPin.ListOfTrustedListsSigningCertificateDigests.Add(Convert.ToHexString(SHA256.HashData(other.RawData)));
        await Assert.ThrowsAsync<CryptographicException>(() => PdfTrustedLists.OpenEuAsync(httpClient, wrongPin, XunitCancellationToken));

        // The digest can be written with colons
        var pin = new PdfTrustedListOptions { ListOfTrustedListsUri = lotlUri };
        pin.ListOfTrustedListsSigningCertificateDigests.Add(string.Join(':', SHA256.HashData(lotlSigner.RawData).Select(item => item.ToString("x2", System.Globalization.CultureInfo.InvariantCulture))));
        var lists = await PdfTrustedLists.OpenEuAsync(httpClient, pin, XunitCancellationToken);
        Assert.Empty(lists.Lists);

        server.Files.Clear();
        await Assert.ThrowsAsync<HttpRequestException>(() => PdfTrustedLists.OpenEuAsync(httpClient, pin, XunitCancellationToken));
    }

    [Theory]
    [InlineData("tampered")]
    [InlineData("two-signatures")]
    [InlineData("nested-signature")]
    [InlineData("extra-reference")]
    [InlineData("wrong-signing-certificate")]
    [InlineData("wrapped")]
    [InlineData("unsigned")]
    public void InvalidSignaturesAreRefused(string attack)
    {
        using var authority = CreateCertificate("Qualified CA", authority: true);
        using var listSigner = CreateCertificate("FR list signer", authority: false);
        using var other = CreateCertificate("Other signer", authority: false);
        var xml = CreateList("FR", [new Service(authority, Granted, LongAgo)]);
        var data = attack switch
        {
            "tampered" => Encoding.UTF8.GetBytes(Encoding.UTF8.GetString(Sign(xml, listSigner)).Replace("Test provider FR", "Evil provider", StringComparison.Ordinal)),
            "two-signatures" => Transform(Sign(xml, listSigner), document =>
            {
                var signature = document.GetElementsByTagName("Signature", "http://www.w3.org/2000/09/xmldsig#")[0]!;
                document.DocumentElement!.AppendChild(signature.CloneNode(deep: true));
            }),
            "nested-signature" => Transform(Sign(xml, listSigner), document =>
            {
                var signature = document.GetElementsByTagName("Signature", "http://www.w3.org/2000/09/xmldsig#")[0]!;
                document.DocumentElement!.FirstChild!.AppendChild(signature);
            }),
            "extra-reference" => Sign(xml, listSigner, extraReference: "#tsl-FR"),
            "wrong-signing-certificate" => Sign(xml, listSigner, signingCertificateDigestOf: other),
            "wrapped" => Transform(Sign(xml, listSigner), document =>
            {
                // A second element with the identifier of the signed properties
                var copy = document.CreateElement("Wrapper", "urn:attack");
                copy.SetAttribute("Id", "signed-properties");
                document.DocumentElement!.FirstChild!.AppendChild(copy);
            }),
            _ => Encoding.UTF8.GetBytes(xml),
        };

        Assert.Throws<CryptographicException>(() => PdfTrustedLists.OpenSigned(new MemoryStream(data), [listSigner]));
    }

    [Fact]
    public void ASignatureWithAnotherCertificateIsRefused()
    {
        using var listSigner = CreateCertificate("FR list signer", authority: false);
        using var other = CreateCertificate("Other signer", authority: false);
        var data = Sign(CreateList("FR", []), listSigner);

        Assert.Throws<CryptographicException>(() => PdfTrustedLists.OpenSigned(new MemoryStream(data), [other]));
        Assert.Throws<InvalidDataException>(() => PdfTrustedLists.OpenSigned(new MemoryStream("<a"u8.ToArray()), [listSigner]));
        Assert.Throws<InvalidDataException>(() => PdfTrustedLists.OpenSigned(new MemoryStream("<!DOCTYPE a [<!ENTITY b 'c'>]><a>&b;</a>"u8.ToArray()), [listSigner]));
        Assert.Throws<InvalidDataException>(() => PdfTrustedList.Load(new MemoryStream("<a/>"u8.ToArray())));
    }

    [Fact]
    public void AWithdrawnStatusAtTheTimeOfTheSignatureIsNotTrusted()
    {
        using var authority = CreateCertificate("Qualified CA", authority: true);
        using var listSigner = CreateCertificate("FR list signer", authority: false);
        using var signer = CreateSigner(authority, "Jane Doe");
        var withdrawnAt = DateTimeOffset.UtcNow.AddHours(-2);
        var service = new Service(authority, Withdrawn, withdrawnAt) { History = [(Granted, LongAgo)] };
        var list = PdfTrustedLists.OpenSigned(new MemoryStream(Sign(CreateList("FR", [service]), listSigner)), [listSigner]);
        var signedFile = SignDocument(signer, authority);

        var options = new PdfSignatureVerificationOptions();
        options.TrustServiceProviders.Add(list);
        var now = PdfSignatureVerifier.Verify(signedFile, options: null, options).Single();
        Assert.False(now.IsTrusted);
        Assert.False(now.TrustService!.IsGranted);
        Assert.False(now.TrustService.IsQualified);
        Assert.Equal(Withdrawn, now.TrustService.Status);

        // Before the withdrawal, the service was granted
        var before = new PdfSignatureVerificationOptions { VerificationTime = withdrawnAt.AddHours(-1) };
        before.TrustServiceProviders.Add(list);
        var signature = PdfSignatureVerifier.Verify(signedFile, options: null, before).Single();
        Assert.True(signature.IsTrusted, signature.ChainStatus.ToString());
        Assert.True(signature.TrustService!.IsQualified);
        Assert.Equal(Granted, signature.TrustService.Status);
        Assert.Equal(Withdrawn, Assert.Single(list.Services).Status);
        Assert.Equal(Granted, Assert.Single(list.Services[0].History).Status);

        // Before the service existed
        Assert.Null(list.GetTrustService(signer, [], LongAgo.AddDays(-1)));
    }

    [Fact]
    public void TheQualifiersOfTheServiceApplyToTheCertificatesTheyMatch()
    {
        const string SealPolicy = "0.4.0.194112.1.3";
        using var authority = CreateCertificate("Qualified CA", authority: true);
        using var listSigner = CreateCertificate("FR list signer", authority: false);
        var service = new Service(authority, Granted, LongAgo)
        {
            AdditionalInformation = [ForeSignatures, "http://uri.etsi.org/TrstSvc/TrustedList/SvcInfoExt/ForeSeals"],
            Qualifiers = [(QcForESeal, SealPolicy), (QcWithQscd, null)],
        };
        var list = PdfTrustedLists.OpenSigned(new MemoryStream(Sign(CreateList("FR", [service]), listSigner)), [listSigner]);
        using var person = CreateSigner(authority, "Jane Doe");
        using var seal = CreateSigner(authority, "Company seal", SealPolicy);

        var personStatus = list.GetTrustService(person, [], DateTimeOffset.UtcNow)!;
        Assert.Equal([QcWithQscd], personStatus.Qualifiers);
        Assert.True(personStatus.IsQualified);

        var sealStatus = list.GetTrustService(seal, [], DateTimeOffset.UtcNow)!;
        Assert.Equal([QcForESeal, QcWithQscd], sealStatus.Qualifiers);
        Assert.False(sealStatus.IsQualified);

        // A service that is not a qualified authority
        var other = new Service(authority, Granted, LongAgo, "http://uri.etsi.org/TrstSvc/Svctype/CA/PKC");
        var otherList = PdfTrustedLists.OpenSigned(new MemoryStream(Sign(CreateList("FR", [other]), listSigner)), [listSigner]);
        var otherStatus = otherList.GetTrustService(person, [], DateTimeOffset.UtcNow)!;
        Assert.True(otherStatus.IsGranted);
        Assert.False(otherStatus.IsQualified);

        // A certificate the list does not know
        using var unknown = CreateCertificate("Unknown CA", authority: true);
        using var stranger = CreateSigner(unknown, "John Doe");
        Assert.Null(list.GetTrustService(stranger, [], DateTimeOffset.UtcNow));
    }

    [Fact]
    public void AnIntermediateAuthorityOfTheChainIsFound()
    {
        using var root = CreateCertificate("Root CA", authority: true);
        using var listSigner = CreateCertificate("FR list signer", authority: false);
        using var intermediateKey = RSA.Create(2048);
        var request = new CertificateRequest("CN=Intermediate CA, C=FR", intermediateKey, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        request.CertificateExtensions.Add(new X509BasicConstraintsExtension(certificateAuthority: true, hasPathLengthConstraint: false, 0, critical: true));
        using var intermediatePublic = request.Create(root, new DateTimeOffset(root.NotBefore).AddDays(1), new DateTimeOffset(root.NotAfter).AddDays(-1), [9]);
        using var intermediate = intermediatePublic.CopyWithPrivateKey(intermediateKey);
        using var signer = CreateSigner(intermediate, "Jane Doe");
        var list = PdfTrustedLists.OpenSigned(new MemoryStream(Sign(CreateList("FR", [new Service(root, Granted, LongAgo)]), listSigner)), [listSigner]);

        Assert.Null(list.GetTrustService(signer, [], DateTimeOffset.UtcNow));
        var status = list.GetTrustService(signer, [intermediatePublic], DateTimeOffset.UtcNow);
        Assert.NotNull(status);
        Assert.Equal(root.Thumbprint, Assert.Single(status.TrustAnchors).Thumbprint);
    }

    [Fact]
    public void AListIsSavedAndLoaded()
    {
        using var authority = CreateCertificate("Qualified CA", authority: true);
        using var listSigner = CreateCertificate("FR list signer", authority: false);
        var data = Sign(CreateList("FR", [new Service(authority, Granted, LongAgo)]), listSigner);
        var list = PdfTrustedLists.OpenSigned(new MemoryStream(data), [listSigner]);

        using var stream = new MemoryStream();
        list.Save(stream);
        Assert.Equal(data, stream.ToArray());
        stream.Position = 0;
        var loaded = PdfTrustedList.Load(stream);
        Assert.Equal("FR", loaded.Territory);
        Assert.Equal(authority.Thumbprint, loaded.Services.Single().Certificates.Single().Thumbprint);
        Assert.Throws<InvalidDataException>(() => PdfTrustedListSet.Load(new MemoryStream(data)));
    }

    private static byte[] SignDocument(X509Certificate2 signer, X509Certificate2 authority)
    {
        var document = new PdfDocument();
        document.Pages.Add(PdfSize.A4).CreateContentBuilder().DrawText("Contract", PdfFont.GetStandardFont(PdfStandardFont.Helvetica), 24, 60, 700);
        var options = new PdfSignatureOptions(signer);
        options.Certificates.Add(authority);
        return PdfSigner.Sign(document, options);
    }

    private static byte[] Transform(byte[] data, Action<XmlDocument> transform)
    {
        var document = new XmlDocument { PreserveWhitespace = true };
        document.Load(new MemoryStream(data));
        transform(document);
        using var stream = new MemoryStream();
        document.Save(stream);
        return stream.ToArray();
    }

    /// <summary>A web server of the tests that serves files from memory.</summary>
    private sealed class TestServer : HttpMessageHandler
    {
        public Dictionary<Uri, byte[]> Files { get; } = [];

        public List<Uri> Requests { get; } = [];

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Requests.Add(request.RequestUri!);
            return Task.FromResult(Files.TryGetValue(request.RequestUri!, out var data)
                ? new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(data) }
                : new HttpResponseMessage(HttpStatusCode.NotFound));
        }
    }
}
