using System.Collections.Concurrent;
using System.Net;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Xml;
using Meziantou.Framework.Pdf.Signing;
using Meziantou.Xunit;
using static Meziantou.Framework.Pdf.TrustedLists.TestTrustedListBuilder;

namespace Meziantou.Framework.Pdf.TrustedLists.Tests;

public sealed class PdfTrustedListTests
{
    private const string XmlDsig = "http://www.w3.org/2000/09/xmldsig#";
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

        // A document time stamp proves a date, not the agreement of a person: a document can have one without being signed
        var signature = PdfSignatureVerifier.Verify(signedFile, options: null, verificationOptions).SingleOrDefault(item => !item.IsDocumentTimestamp);
        var isQualified = signature is not null && signature.IsValid && signature.IsTrusted == true && signature.TrustService?.IsQualified == true;
        #endregion

        Assert.NotNull(signature);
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
        Assert.True(trustedList.NextUpdate > DateTimeOffset.UtcNow);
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
        Assert.Equal(lotlUri, server.Requests.First());
        Assert.Equal([deUri, frUri], server.Requests.Skip(1).OrderBy(uri => uri.AbsoluteUri, StringComparer.Ordinal));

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

    [Fact]
    public async Task AServerThatFailsDoesNotStopTheOtherLists()
    {
        using var lotlSigner = CreateCertificate("EU list signer", authority: false);
        using var listSigner = CreateCertificate("List signer", authority: false);
        using var server = new TestServer();
        var lotlUri = new Uri("https://lists.example.com/eu-lotl.xml");
        var ftpUri = new Uri("ftp://lists.example.com/ftp.xml");
        string[] territories = ["AT", "BE", "CY", "DE", "FR", "IT"];
        server.Files[lotlUri] = Sign(CreateList("EU", [], [new Pointer("ES", ftpUri, listSigner), .. territories.Select(territory => new Pointer(territory, GetUri(territory), listSigner))]), lotlSigner);
        foreach (var territory in territories)
        {
            server.Files[GetUri(territory)] = Sign(CreateList(territory, []), listSigner);
        }

        // The connection is cut in the content, the content never ends, the list is too large
        server.Contents[GetUri("AT")] = () => new StreamContent(new BrokenStream(waits: false));
        server.Contents[GetUri("CY")] = () => new StreamContent(new BrokenStream(waits: true));
        server.Files[GetUri("DE")] = new byte[1024 * 1024];
        using var httpClient = new HttpClient(server) { Timeout = TimeSpan.FromSeconds(5) };
        var options = new PdfTrustedListOptions { ListOfTrustedListsUri = lotlUri, MaxListSize = 512 * 1024 };
        options.ListOfTrustedListsSigningCertificates.Add(lotlSigner);

        // The lists and the failures are in the order of the pointers
        var lists = await PdfTrustedLists.OpenEuAsync(httpClient, options, XunitCancellationToken);
        Assert.Equal(["BE", "FR", "IT"], lists.Lists.Select(list => list.Territory));
        Assert.Equal(["ES", "AT", "CY", "DE"], lists.Failures.Select(failure => failure.Territory));
        Assert.IsType<HttpRequestException>(lists.Failures[0].Exception);
        Assert.IsType<HttpRequestException>(lists.Failures[1].Exception);
        Assert.IsType<TimeoutException>(Assert.IsType<HttpRequestException>(lists.Failures[2].Exception).InnerException);
        Assert.IsType<InvalidDataException>(lists.Failures[3].Exception);
        Assert.DoesNotContain(ftpUri, server.Requests);

        // The caller cancels while a server does not answer
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(XunitCancellationToken);
        server.Contents[GetUri("CY")] = () =>
        {
            cancellation.Cancel();
            return new StreamContent(new BrokenStream(waits: true));
        };
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => PdfTrustedLists.OpenEuAsync(httpClient, options, cancellation.Token));

        // The list of trusted lists itself
        server.Contents[lotlUri] = () => new StreamContent(new BrokenStream(waits: false));
        await Assert.ThrowsAsync<HttpRequestException>(() => PdfTrustedLists.OpenEuAsync(httpClient, options, XunitCancellationToken));

        static Uri GetUri(string territory) => new("https://lists.example.com/" + territory + ".xml");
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

    [Theory]
    [InlineData("http://www.w3.org/2001/04/xmldsig-more#ecdsa-sha256", "P-256")]
    [InlineData("http://www.w3.org/2001/04/xmldsig-more#ecdsa-sha384", "P-384")]
    [InlineData("http://www.w3.org/2001/04/xmldsig-more#ecdsa-sha512", "P-521")]
    [InlineData("http://www.w3.org/2007/05/xmldsig-more#sha256-rsa-MGF1", null)]
    [InlineData("http://www.w3.org/2007/05/xmldsig-more#sha384-rsa-MGF1", null)]
    [InlineData("http://www.w3.org/2007/05/xmldsig-more#sha512-rsa-MGF1", null)]
    public void EcdsaAndPssSignaturesAreChecked(string algorithm, string? curve)
    {
        using var listSigner = CreateListSigner();
        using var other = CreateListSigner();
        using var authority = CreateCertificate("Qualified CA", authority: true);
        var xml = CreateList("FR", [new Service(authority, Granted, LongAgo)]);
        var data = Sign(xml, listSigner, signatureAlgorithm: algorithm);
        Assert.Equal("FR", PdfTrustedLists.OpenSigned(new MemoryStream(data), [listSigner]).Territory);

        // Another certificate, or the signature of another key with the certificate of the signer
        AssertRefused(data, other);
        var signatureOfOther = GetValue(Sign(xml, other, signatureAlgorithm: algorithm), "SignatureValue");
        AssertRefused(SetValue(data, "SignatureValue", signatureOfOther));

        // The list, its digest, the signed properties, the value of the signature
        AssertRefused(Encoding.UTF8.GetBytes(Encoding.UTF8.GetString(data).Replace("Test provider FR", "Evil provider", StringComparison.Ordinal)));
        AssertRefused(SetValue(data, "DigestValue", Convert.ToBase64String(new byte[32])));
        AssertRefused(Encoding.UTF8.GetBytes(Encoding.UTF8.GetString(data).Replace("2026-01-01T00:00:00Z</xades:SigningTime>", "2027-01-01T00:00:00Z</xades:SigningTime>", StringComparison.Ordinal)));
        AssertRefused(SetValue(data, "SignatureValue", ""));
        AssertRefused(SetValue(data, "SignatureValue", "AAAA"));
        var value = Convert.FromBase64String(GetValue(data, "SignatureValue"));
        value[^1] ^= 1;
        AssertRefused(SetValue(data, "SignatureValue", Convert.ToBase64String(value)));

        // The truncated values of HMAC
        foreach (var length in new[] { 0, 8 })
        {
            AssertRefused(Transform(data, document =>
            {
                var method = document.GetElementsByTagName("SignatureMethod", XmlDsig)[0]!;
                method.AppendChild(document.CreateElement("HMACOutputLength", XmlDsig))!.InnerText = length.ToString(System.Globalization.CultureInfo.InvariantCulture);
                document.GetElementsByTagName("SignatureValue", XmlDsig)[0]!.InnerText = Convert.ToBase64String(new byte[length / 8]);
            }));
        }

        X509Certificate2 CreateListSigner() => curve is null ? CreateCertificate("FR list signer", authority: false) : CreateEcdsaCertificate("FR list signer", ECCurve.CreateFromFriendlyName(curve switch { "P-256" => "nistP256", "P-384" => "nistP384", _ => "nistP521" }));

        void AssertRefused(byte[] list, X509Certificate2? certificate = null) => Assert.Throws<CryptographicException>(() => PdfTrustedLists.OpenSigned(new MemoryStream(list), [certificate ?? listSigner]));
    }

    [Theory]
    [InlineData("http://www.w3.org/2001/04/xmldsig-more#ecdsa-sha1")]
    [InlineData("http://www.w3.org/2007/05/xmldsig-more#rsa-pss")]
    [InlineData("http://www.w3.org/2000/09/xmldsig#hmac-sha1")]
    public void AnAlgorithmThatIsNotSupportedIsReported(string algorithm)
    {
        using var listSigner = CreateCertificate("FR list signer", authority: false);
        var data = Transform(Sign(CreateList("FR", []), listSigner), document => ((XmlElement)document.GetElementsByTagName("SignatureMethod", XmlDsig)[0]!).SetAttribute("Algorithm", algorithm));

        var exception = Assert.Throws<CryptographicException>(() => PdfTrustedLists.OpenSigned(new MemoryStream(data), [listSigner]));
        Assert.Contains($"'{algorithm}' of the signature of the trusted list is not supported", exception.Message, StringComparison.Ordinal);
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
    public void ATrustServiceIsReportedForAValidCertificationPathOnly()
    {
        using var authority = CreateCertificate("Qualified CA", authority: true);
        using var listSigner = CreateCertificate("FR list signer", authority: false);
        using var signer = CreateSigner(authority, "Jane Doe");
        var list = PdfTrustedLists.OpenSigned(new MemoryStream(Sign(CreateList("FR", [new Service(authority, Granted, LongAgo)]), listSigner)), [listSigner]);
        var signedFile = SignDocument(signer, authority);

        // The list finds the service by the names and the signatures of the certificates, whatever their validity
        var later = DateTimeOffset.UtcNow.AddYears(10);
        Assert.NotNull(list.GetTrustService(signer, [], later));

        // The verification reports it only when the chain of the signer is valid at the time
        var options = new PdfSignatureVerificationOptions { VerificationTime = later };
        options.TrustServiceProviders.Add(list);
        var signature = PdfSignatureVerifier.Verify(signedFile, options: null, options).Single();
        Assert.False(signature.IsTrusted);
        Assert.Null(signature.TrustService);
    }

    [Fact]
    public async Task OutOfDateListsAreRefused()
    {
        using var lotlSigner = CreateCertificate("EU list signer", authority: false);
        using var frSigner = CreateCertificate("FR list signer", authority: false);
        using var authority = CreateCertificate("Qualified CA", authority: true);
        using var server = new TestServer();
        var lotlUri = new Uri("https://lists.example.com/eu-lotl.xml");
        var frUri = new Uri("https://lists.example.com/fr.xml");
        var expired = DateTimeOffset.UtcNow.AddDays(-1);
        server.Files[lotlUri] = Sign(CreateList("EU", [], [new Pointer("FR", frUri, frSigner)]), lotlSigner);
        server.Files[frUri] = Sign(CreateList("FR", [new Service(authority, Granted, LongAgo)], nextUpdate: expired), frSigner);
        using var httpClient = new HttpClient(server);
        var options = new PdfTrustedListOptions { ListOfTrustedListsUri = lotlUri };
        options.ListOfTrustedListsSigningCertificates.Add(lotlSigner);

        // An expired list of a territory is a failure
        var lists = await PdfTrustedLists.OpenEuAsync(httpClient, options, XunitCancellationToken);
        Assert.Empty(lists.Lists);
        Assert.IsType<InvalidDataException>(Assert.Single(lists.Failures).Exception);

        var allowed = new PdfTrustedListOptions { ListOfTrustedListsUri = lotlUri, AllowExpiredLists = true };
        allowed.ListOfTrustedListsSigningCertificates.Add(lotlSigner);
        Assert.Equal(["FR"], (await PdfTrustedLists.OpenEuAsync(httpClient, allowed, XunitCancellationToken)).Lists.Select(list => list.Territory));

        // An expired list of trusted lists is refused
        server.Files[lotlUri] = Sign(CreateList("EU", [], [new Pointer("FR", frUri, frSigner)], nextUpdate: expired), lotlSigner);
        await Assert.ThrowsAsync<InvalidDataException>(() => PdfTrustedLists.OpenEuAsync(httpClient, options, XunitCancellationToken));
        Assert.Equal("EU", (await PdfTrustedLists.OpenEuAsync(httpClient, allowed, XunitCancellationToken)).ListOfTrustedLists.Territory);
    }

    [Fact]
    public void TheIdentityOfAServiceIsTheOneOfItsStatusAtTheTime()
    {
        using var oldAuthority = CreateCertificate("Qualified CA 2020", authority: true);
        using var newAuthority = CreateCertificate("Qualified CA 2026", authority: true);
        using var listSigner = CreateCertificate("FR list signer", authority: false);
        var changedAt = DateTimeOffset.UtcNow.AddDays(-10);
        var service = new Service(newAuthority, Granted, changedAt) { History = [(Granted, LongAgo)], HistoryCertificate = oldAuthority, HistoryHasCertificates = true };
        var list = PdfTrustedLists.OpenSigned(new MemoryStream(Sign(CreateList("FR", [service]), listSigner)), [listSigner]);
        using var oldSigner = CreateSigner(oldAuthority, "Jane Doe");
        using var newSigner = CreateSigner(newAuthority, "John Doe");

        Assert.Equal(oldAuthority.Thumbprint, Assert.Single(Assert.Single(list.Services[0].History).Certificates).Thumbprint);
        Assert.Equal(newAuthority.Thumbprint, Assert.Single(list.Services[0].Certificates).Thumbprint);

        // The certificate of the history identifies the service before the change only, and the current one after it
        Assert.Equal(oldAuthority.Thumbprint, Assert.Single(list.GetTrustService(oldSigner, [], changedAt.AddDays(-1))!.TrustAnchors).Thumbprint);
        Assert.Null(list.GetTrustService(oldSigner, [], changedAt.AddDays(1)));
        Assert.Null(list.GetTrustService(newSigner, [], changedAt.AddDays(-1)));
        Assert.NotNull(list.GetTrustService(newSigner, [], changedAt.AddDays(1)));
    }

    [Theory]
    [InlineData(true, false)]
    [InlineData(false, false)]
    [InlineData(false, true)]
    public void TheHistoryIdentifiesTheServiceWithItsKeyIdentifier(bool hasCertificates, bool hasKeyIdentifierExtension)
    {
        using var authority = CreateCertificate("Qualified CA", authority: true, keyIdentifier: hasKeyIdentifierExtension ? [1, 2, 3, 4] : null);
        using var signer = CreateSigner(authority, "Jane Doe");
        var changedAt = DateTimeOffset.UtcNow.AddHours(-1);
        var list = Load(new Service(authority, Withdrawn, changedAt) { History = [(Granted, LongAgo)], HistoryHasCertificates = hasCertificates });

        var status = list.GetTrustService(signer, [], changedAt.AddHours(-1));
        Assert.NotNull(status);
        Assert.True(status.IsGranted);
        Assert.True(status.IsQualified);
        Assert.Equal(authority.Thumbprint, Assert.Single(status.TrustAnchors).Thumbprint);
        Assert.Equal(hasCertificates ? 1 : 0, Assert.Single(list.Services[0].History).Certificates.Count);

        // The status that follows
        Assert.False(list.GetTrustService(signer, [], changedAt.AddMinutes(1))!.IsGranted);

        // Another key identifier does not match
        using var other = CreateCertificate("Qualified CA", authority: true);
        var otherList = Load(new Service(authority, Withdrawn, changedAt) { History = [(Granted, LongAgo)], HistoryCertificate = other, HistoryHasCertificates = hasCertificates });
        Assert.Null(otherList.GetTrustService(signer, [], changedAt.AddHours(-1)));
    }

    [Fact]
    public void TheTypeOfTheServiceMustFitTheCertificate()
    {
        using var authority = CreateCertificate("Qualified CA", authority: true);
        using var signer = CreateSigner(authority, "Jane Doe");
        using var timestampAuthority = CreateSigner(authority, "Time stamp authority", new SignerOptions { IsTimestampAuthority = true });
        var now = DateTimeOffset.UtcNow;
        var qualifiedCa = new Service(authority, Granted, LongAgo);
        var nonQualifiedCa = new Service(authority, Granted, LongAgo, NonQualifiedCa);
        var withdrawnNonQualifiedCa = new Service(authority, Withdrawn, LongAgo, NonQualifiedCa);
        var timestamps = new Service(authority, Granted, LongAgo, QualifiedTsa);
        var ocsp = new Service(authority, Granted, LongAgo, OcspQc);

        // A signer: the services that issue certificates only
        AssertService(signer, null, false, false, timestamps);
        AssertService(signer, null, false, false, ocsp);
        AssertService(signer, NonQualifiedCa, true, false, nonQualifiedCa, timestamps, ocsp);
        AssertService(signer, QualifiedCa, true, true, qualifiedCa, nonQualifiedCa, timestamps, ocsp);
        AssertService(signer, QualifiedCa, true, true, qualifiedCa, withdrawnNonQualifiedCa);
        AssertService(signer, NonQualifiedCa, true, false, qualifiedCa with { Status = Withdrawn }, nonQualifiedCa);

        // The same type with two statuses: the list does not confirm the qualification, nor the trust
        AssertService(signer, QualifiedCa, false, false, qualifiedCa, qualifiedCa with { Status = Withdrawn });

        // A time stamp authority: the qualified time stamp authorities qualify it, a certificate authority does not
        AssertService(timestampAuthority, QualifiedTsa, true, true, timestamps);
        AssertService(timestampAuthority, QualifiedTsa, true, true, qualifiedCa, timestamps, ocsp);
        AssertService(timestampAuthority, QualifiedTsa, false, false, qualifiedCa, timestamps with { Status = Withdrawn });
        AssertService(timestampAuthority, QualifiedCa, true, false, qualifiedCa);
        AssertService(timestampAuthority, null, false, false, ocsp);

        void AssertService(X509Certificate2 certificate, string? type, bool isGranted, bool isQualified, params Service[] services)
        {
            // Each rotation, and each one reversed
            for (var i = 0; i < services.Length; i++)
            {
                Service[] rotated = [.. services[i..], .. services[..i]];
                foreach (var order in new[] { rotated, rotated.Reverse().ToArray() })
                {
                    var status = Load(order).GetTrustService(certificate, [], now);
                    Assert.Equal(type, status?.ServiceType);
                    Assert.Equal(isGranted, status?.IsGranted ?? false);
                    Assert.Equal(isQualified, status?.IsQualified ?? false);
                }
            }
        }
    }

    [Fact]
    public void ATimestampAuthorityIsNotTheTrustServiceOfASigner()
    {
        using var authority = CreateCertificate("Qualified TSA", authority: true);
        var list = Load(new Service(authority, Granted, LongAgo, QualifiedTsa));

        // Even when the signer signs the document with the certificate of a time stamp authority
        foreach (var isTimestampAuthority in new[] { false, true })
        {
            using var signer = CreateSigner(authority, "Jane Doe", new SignerOptions { IsTimestampAuthority = isTimestampAuthority });
            Assert.Equal(isTimestampAuthority, list.GetTrustService(signer, [], DateTimeOffset.UtcNow)?.IsQualified ?? false);

            var options = new PdfSignatureVerificationOptions();
            options.TrustServiceProviders.Add(list);
            var signature = PdfSignatureVerifier.Verify(SignDocument(signer, authority), options: null, options).Single();
            Assert.True(signature.IsValid);
            Assert.False(signature.IsTrusted);
            Assert.Null(signature.TrustService);
        }
    }

    [Fact]
    public void TheServiceMustBeQualifiedWhenTheCertificateIsIssued()
    {
        using var authority = CreateCertificate("Qualified CA", authority: true, notBefore: LongAgo);
        var grantedAt = DateTimeOffset.UtcNow.AddDays(-10);
        using var early = CreateSigner(authority, "Jane Doe", new SignerOptions { NotBefore = grantedAt.AddDays(-1) });
        using var late = CreateSigner(authority, "John Doe", new SignerOptions { NotBefore = grantedAt.AddDays(1) });
        using var earlyTimestampAuthority = CreateSigner(authority, "Time stamp authority", new SignerOptions { NotBefore = grantedAt.AddDays(-1), IsTimestampAuthority = true });
        var now = DateTimeOffset.UtcNow;

        // Withdrawn when the certificate was issued, or not listed yet
        foreach (var service in new[] { new Service(authority, Granted, grantedAt) { History = [(Withdrawn, LongAgo)] }, new Service(authority, Granted, grantedAt) })
        {
            var list = Load(service);
            var status = list.GetTrustService(early, [], now)!;
            Assert.True(status.IsGranted);
            Assert.False(status.IsQualified);
            Assert.True(list.GetTrustService(late, [], now)!.IsQualified);
            Assert.Equal(status.IsQualified, list.Services[0].GetStatus(early, now, list.Services[0].Certificates[0])!.IsQualified);

            // The status of a time stamp authority is the one at the time of the time stamp (ETSI TS 119 615, 4.6.4)
            Assert.True(Load(service with { Type = QualifiedTsa }).GetTrustService(earlyTimestampAuthority, [], now)!.IsQualified);
        }

        // Granted when the certificate was issued, with another status since
        var renewed = Load(new Service(authority, Granted, grantedAt) { History = [(Granted, LongAgo)] });
        Assert.True(renewed.GetTrustService(early, [], now)!.IsQualified);
    }

    [Fact]
    public void TheUsageOfAServiceIsNotCheckedBeforeTheRegulation()
    {
        var issuedAt = new DateTimeOffset(2015, 1, 1, 0, 0, 0, TimeSpan.Zero);
        using var authority = CreateCertificate("Qualified CA", authority: true, notBefore: issuedAt.AddYears(-1));
        using var signer = CreateSigner(authority, "Jane Doe", new SignerOptions { NotBefore = issuedAt });
        const string RootCa = "http://uri.etsi.org/TrstSvc/TrustedList/SvcInfoExt/RootCA-QC";
        var list = Load(new Service(authority, Granted, new DateTimeOffset(2016, 6, 30, 22, 0, 0, TimeSpan.Zero))
        {
            AdditionalInformation = [RootCa],
            History = [("http://uri.etsi.org/TrstSvc/TrustedList/Svcstatus/undersupervision", issuedAt.AddYears(-1))],
        });

        Assert.True(list.GetTrustService(signer, [], issuedAt.AddMonths(6))!.IsQualified);
        Assert.False(list.GetTrustService(signer, [], issuedAt.AddYears(2))!.IsQualified);
    }

    [Theory]
    [InlineData(null, false)]
    [InlineData(X509KeyUsageFlags.DigitalSignature, true)]
    [InlineData(X509KeyUsageFlags.NonRepudiation, false)]
    public void AKeyUsageCriterionNeedsTheExtension(X509KeyUsageFlags? usages, bool isMatch)
    {
        using var authority = CreateCertificate("Qualified CA", authority: true);
        using var signer = CreateSigner(authority, "Jane Doe", new SignerOptions { KeyUsages = usages });
        var list = Load(new Service(authority, Granted, LongAgo) { Qualifiers = [(QcForESig, null)], NonRepudiation = false });

        Assert.Equal(isMatch ? [QcForESig] : [], list.GetTrustService(signer, [], DateTimeOffset.UtcNow)!.Qualifiers);
    }

    [Theory]
    [InlineData("2.5.29.15")]
    [InlineData("2.5.29.32")]
    public void AnExtensionThatCannotBeReadWithholdsTheQualification(string extension)
    {
        using var authority = CreateCertificate("Qualified CA", authority: true);
        using var key = RSA.Create(2048);
        var request = new CertificateRequest("CN=Jane Doe", key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        request.CertificateExtensions.Add(new X509Extension(extension, [0x30, 0x05, 0x01], critical: false));
        using var signer = request.Create(authority, DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(1), [1]);
        const string NotQualified = "http://uri.etsi.org/TrstSvc/TrustedList/SvcInfoExt/NotQualified";
        var list = Load(new Service(authority, Granted, LongAgo) { Qualifiers = [(NotQualified, extension == "2.5.29.32" ? "1.2.3" : null)] });

        var status = list.GetTrustService(signer, [], DateTimeOffset.UtcNow)!;
        Assert.True(status.IsGranted);
        Assert.False(status.IsQualified);
    }

    [Fact]
    public void AMalformedCertificateDoesNotPreventTheLookups()
    {
        using var authority = CreateCertificate("Qualified CA", authority: true);
        using var malformed = CreateCertificate("Malformed CA", authority: true);
        using var signer = CreateSigner(authority, "Jane Doe");

        // The last byte of the object identifier of the key algorithm (rsaEncryption) says that another byte follows
        var malformedData = malformed.RawData;
        byte[] rsaEncryption = [0x2A, 0x86, 0x48, 0x86, 0xF7, 0x0D, 0x01, 0x01, 0x01];
        var index = malformedData.AsSpan().IndexOf(rsaEncryption);
        Assert.True(index >= 0);
        malformedData[index + rsaEncryption.Length - 1] = 0x81;

        var xml = CreateList("FR", [new Service(malformed, Granted, LongAgo), new Service(authority, Granted, LongAgo) { AdditionalInformation = [ForeSignatures] }]);
        var malformedXml = xml.Replace(Convert.ToBase64String(malformed.RawData), Convert.ToBase64String(malformedData), StringComparison.Ordinal);
        Assert.NotEqual(xml, malformedXml);

        var list = PdfTrustedList.Load(new MemoryStream(Encoding.UTF8.GetBytes(malformedXml)));
        var status = list.GetTrustService(signer, [], DateTimeOffset.UtcNow);

        Assert.NotNull(status);
        Assert.Equal(authority.Thumbprint, Assert.Single(status.TrustAnchors).Thumbprint);
    }

    [Fact]
    public void ACertificateWithAnUnreadableExtensionIdentifiesNoService()
    {
        using var authority = CreateCertificate("Qualified CA", authority: true);
        using var malformed = CreateCertificate("Malformed CA", authority: true);
        using var signer = CreateSigner(authority, "Jane Doe");

        // The last byte of the object identifier of the first extension says that another byte follows: macOS and OpenSSL do not
        // read the certificate, and Windows reads an extension without identifier, which .NET refuses
        var malformedData = malformed.RawData;
        var index = malformedData.AsSpan().IndexOf((ReadOnlySpan<byte>)[0x06, 0x03, 0x55, 0x1D]);
        Assert.True(index >= 0);
        malformedData[index + 4] |= 0x80;

        // The history of the services has key identifiers, which are compared to the ones of the certificates
        var xml = CreateList("FR", [new Service(malformed, Withdrawn, DateTimeOffset.UtcNow.AddYears(1)) { History = [(Granted, LongAgo)] }, new Service(authority, Granted, LongAgo) { AdditionalInformation = [ForeSignatures] }]);
        var malformedXml = xml.Replace(Convert.ToBase64String(malformed.RawData), Convert.ToBase64String(malformedData), StringComparison.Ordinal);
        Assert.NotEqual(xml, malformedXml);

        var list = PdfTrustedList.Load(new MemoryStream(Encoding.UTF8.GetBytes(malformedXml)));
        Assert.Empty(list.Services[0].Certificates);
        var status = list.GetTrustService(signer, [], DateTimeOffset.UtcNow);
        Assert.NotNull(status);
        Assert.Equal(authority.Thumbprint, Assert.Single(status.TrustAnchors).Thumbprint);
    }

    [Fact, RunIf(TestOperatingSystems.Windows)]
    public void TheExtensionsThatWindowsCannotReadAreUnknown()
    {
        // The certificates that the application gives are not checked when they are loaded. The other systems do not load this one
        using var authority = CreateCertificate("Qualified CA", authority: true);
        var data = authority.RawData;
        data[data.AsSpan().IndexOf((ReadOnlySpan<byte>)[0x06, 0x03, 0x55, 0x1D]) + 4] |= 0x80;
        using var certificate = X509CertificateLoader.LoadCertificate(data);

        Assert.False(CertificateHelpers.TryGetPolicies(certificate, out _));
        Assert.False(CertificateHelpers.TryGetKeyUsages(certificate, out _));
        Assert.False(CertificateHelpers.IsTimestampAuthority(certificate));
        Assert.Equal(new X509SubjectKeyIdentifierExtension(authority.PublicKey, critical: false).SubjectKeyIdentifierBytes.ToArray(), CertificateHelpers.GetKeyIdentifier(certificate).ToArray());

        var service = Assert.Single(Load(new Service(authority, Withdrawn, DateTimeOffset.UtcNow.AddYears(1)) { History = [(Granted, LongAgo)] }).Services);
        Assert.NotNull(service.GetStatus(certificate, DateTimeOffset.UtcNow, authority));
    }

    [Fact]
    public void ALookupDoesNotDependOnTheNumberOfServices()
    {
        using var unknown = CreateCertificate("Unknown CA", authority: true);
        using var stranger = CreateSigner(unknown, "John Doe");
        using var signer = CreateCertificate("Signer", authority: false);
        var small = Allocate(10);
        var large = Allocate(1000);
        Assert.True(large <= small + 1024, $"{small} bytes with 10 services, {large} bytes with 1000 services");

        long Allocate(int count)
        {
            var certificates = Enumerable.Range(0, count).Select(index => CreateEcdsaCertificate("CA " + index.ToString(System.Globalization.CultureInfo.InvariantCulture), ECCurve.NamedCurves.nistP256)).ToList();
            var list = Load([.. certificates.Select(certificate => new Service(certificate, Granted, LongAgo))]);
            var set = new PdfTrustedListSet(list, [list], []);
            X509Certificate2[] others = [unknown];

            // The first lookups build the index and read the certificates
            for (var i = 0; i < 2; i++)
            {
                Assert.Null(list.GetTrustService(stranger, others, DateTimeOffset.UtcNow));
                Assert.Null(set.GetTrustService(stranger, others, DateTimeOffset.UtcNow));
            }

            var start = GC.GetAllocatedBytesForCurrentThread();
            list.GetTrustService(stranger, others, DateTimeOffset.UtcNow);
            set.GetTrustService(stranger, others, DateTimeOffset.UtcNow);
            var result = GC.GetAllocatedBytesForCurrentThread() - start;
            certificates.ForEach(certificate => certificate.Dispose());
            return result;
        }
    }

    [Fact]
    public void ACriterionThatCannotBeEvaluatedWithholdsTheQualification()
    {
        using var authority = CreateCertificate("Qualified CA", authority: true);
        using var listSigner = CreateCertificate("FR list signer", authority: false);
        using var signer = CreateSigner(authority, "Jane Doe");
        const string NotQualified = "http://uri.etsi.org/TrstSvc/TrustedList/SvcInfoExt/NotQualified";

        // The certificate has the key usage of the criteria, but the criteria also check an attribute of its subject
        var service = new Service(authority, Granted, LongAgo) { Qualifiers = [(NotQualified, null)], HasUnknownCriterion = true };
        var list = PdfTrustedLists.OpenSigned(new MemoryStream(Sign(CreateList("FR", [service]), listSigner)), [listSigner]);
        var status = list.GetTrustService(signer, [], DateTimeOffset.UtcNow)!;
        Assert.True(status.IsGranted);
        Assert.Empty(status.Qualifiers);
        Assert.False(status.IsQualified);

        // Without it, the criteria are evaluated
        var known = new Service(authority, Granted, LongAgo) { Qualifiers = [(NotQualified, null)] };
        var knownList = PdfTrustedLists.OpenSigned(new MemoryStream(Sign(CreateList("FR", [known]), listSigner)), [listSigner]);
        Assert.Equal([NotQualified], knownList.GetTrustService(signer, [], DateTimeOffset.UtcNow)!.Qualifiers);
    }

    [Fact]
    public void TheSignerIsAPinnedCertificateOfTheKeyInformation()
    {
        using var listSigner = CreateCertificate("FR list signer", authority: false);
        using var other = CreateCertificate("Other signer", authority: false);
        var data = Sign(CreateList("FR", []), listSigner, keyInfoCertificates: [other]);

        // The first certificate of the key information is pinned too, but did not sign the list
        Assert.Equal("FR", PdfTrustedLists.OpenSigned(new MemoryStream(data), [other, listSigner]).Territory);
        Assert.Equal("FR", PdfTrustedLists.OpenSigned(new MemoryStream(data), [listSigner]).Territory);
        Assert.Throws<CryptographicException>(() => PdfTrustedLists.OpenSigned(new MemoryStream(data), [other]));
    }

    [Fact]
    public void ASetLargerThanAListIsSavedAndLoaded()
    {
        // Two lists of 40 MB: the saved set is larger than the limit of one list
        var padding = new string('x', 40 * 1024 * 1024);
        var lists = new[] { "EU", "FR" }.Select(territory =>
        {
            var xml = CreateList(territory, []).Replace("</tsl:TrustServiceStatusList>", "<!--" + padding + "--></tsl:TrustServiceStatusList>", StringComparison.Ordinal);
            return PdfTrustedList.Load(new MemoryStream(Encoding.UTF8.GetBytes(xml)));
        }).ToList();
        var set = new PdfTrustedListSet(lists[0], [lists[1]], []);

        using var stream = new MemoryStream();
        set.Save(stream);
        Assert.True(stream.Length > 64 * 1024 * 1024);
        stream.Position = 0;
        var loaded = PdfTrustedListSet.Load(stream);
        Assert.Equal("EU", loaded.ListOfTrustedLists.Territory);
        Assert.Equal(["FR"], loaded.Lists.Select(list => list.Territory));
    }

    [Theory]
    [InlineData("nested")]
    [InlineData("attributes")]
    [InlineData("nested-attributes")]
    public void AListWithTooManyLevelsOrAttributesIsRefused(string shape)
    {
        static string Attributes(int start, int count) => string.Concat(Enumerable.Range(start, count).Select(i => $" xmlns:n{i}=\"urn:n{i}\""));
        Func<int, string> create = shape switch
        {
            "nested" => count => string.Concat(Enumerable.Repeat("<z>", count)) + string.Concat(Enumerable.Repeat("</z>", count)),
            "attributes" => count => $"<z{Attributes(0, count)}/>",
            _ => count => $"<z{Attributes(0, count / 2)}><z{Attributes(count / 2, count - (count / 2))}/></z>",
        };
        using var signer = CreateCertificate("FR list signer", authority: false);
        
        // The checks of the signatures of .NET have a lower limit of levels
        var accepted = Sign(Insert(shape == "nested" ? 40 : 200), signer);
        var refused = Encoding.UTF8.GetBytes(Insert(1001));

        Assert.Equal("FR", PdfTrustedLists.OpenSigned(new MemoryStream(accepted), [signer]).Territory);
        Assert.Equal("FR", PdfTrustedList.Load(new MemoryStream(accepted)).Territory);
        Assert.Throws<InvalidDataException>(() => PdfTrustedLists.OpenSigned(new MemoryStream(refused), [signer]));
        Assert.Throws<InvalidDataException>(() => PdfTrustedList.Load(new MemoryStream(refused)));

        string Insert(int count) => CreateList("FR", []).Replace("</tsl:TrustServiceStatusList>", create(count) + "</tsl:TrustServiceStatusList>", StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AListWhoseElementsRepeatALongNamespaceIsRefused(bool attribute)
    {
        using var signer = CreateCertificate("FR list signer", authority: false);
        var element = attribute ? "<z n:a=''/>" : "<n:z/>";
        var accepted = Sign(Insert(1000, 100), signer);
        var refused = Encoding.UTF8.GetBytes(Insert(10_000, 5000));

        Assert.Equal("FR", PdfTrustedLists.OpenSigned(new MemoryStream(accepted), [signer]).Territory);
        Assert.Throws<InvalidDataException>(() => PdfTrustedLists.OpenSigned(new MemoryStream(refused), [signer]));
        Assert.Throws<InvalidDataException>(() => PdfTrustedList.Load(new MemoryStream(refused)));

        // The elements that their parent gives the namespace to do not declare it again
        var nested = Insert(10_000, 5000).Replace("<z ", "<n:z ", StringComparison.Ordinal).Replace("</z>", "</n:z>", StringComparison.Ordinal);
        Assert.Equal("FR", PdfTrustedList.Load(new MemoryStream(Encoding.UTF8.GetBytes(nested))).Territory);

        string Insert(int length, int count) => CreateList("FR", []).Replace("</tsl:TrustServiceStatusList>", $"<z xmlns:n=\"{new string('n', length)}\">" + string.Concat(Enumerable.Repeat(element.Replace("<z ", "<y ", StringComparison.Ordinal), count)) + "</z></tsl:TrustServiceStatusList>", StringComparison.Ordinal);
    }

    [Fact]
    public void TheNamespacesOfAListAreFarBelowTheLimit()
    {
        using var authority = CreateCertificate("Qualified CA", authority: true);
        using var signer = CreateCertificate("FR list signer", authority: false);
        var service = new Service(authority, Withdrawn, LongAgo.AddYears(1)) { History = [(Granted, LongAgo)], Qualifiers = [(QcForESeal, "0.4.0.194112.1.3"), (QcWithQscd, null)], AdditionalInformation = [ForeSignatures] };
        var data = Sign(CreateList("FR", Enumerable.Repeat(service, 1000)), signer);

        var characters = TrustedListSignature.CheckShape(data);

        Assert.InRange(characters, 1000, TrustedListSignature.MaxRepeatedNamespaceCharacters / 20);
        Assert.HasCount(1000, PdfTrustedLists.OpenSigned(new MemoryStream(data), [signer]).Services);
    }

    [Fact]
    public void ACertificateThatTheKeyInformationRepeatsIsCheckedOnce()
    {
        using var signer = CreateCertificate("FR list signer", authority: false);
        var list = CreateList("FR", []).Replace("</tsl:TrustServiceStatusList>", string.Concat(Enumerable.Repeat("<z/>", 20_000)) + "</tsl:TrustServiceStatusList>", StringComparison.Ordinal);
        Allocate(1);
        var once = Allocate(1);
        var repeated = Allocate(20);

        Assert.True(repeated < once * 2, $"{once} bytes with a certificate, {repeated} bytes with 20 copies");

        long Allocate(int count)
        {
            // The signature is not the one of the list: each certificate is tried
            var data = Encoding.UTF8.GetString(Sign(list, signer, keyInfoCertificates: Enumerable.Repeat(signer, count))).Replace("<z", "<y", StringComparison.Ordinal);
            var before = GC.GetAllocatedBytesForCurrentThread();
            Assert.Throws<CryptographicException>(() => PdfTrustedLists.OpenSigned(new MemoryStream(Encoding.UTF8.GetBytes(data)), [signer]));
            return GC.GetAllocatedBytesForCurrentThread() - before;
        }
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

    private static PdfTrustedList Load(params Service[] services) => PdfTrustedList.Load(new MemoryStream(Encoding.UTF8.GetBytes(CreateList("FR", services))));

    private static string GetValue(byte[] data, string element)
    {
        var document = new XmlDocument { PreserveWhitespace = true };
        document.Load(new MemoryStream(data));
        return document.GetElementsByTagName(element, XmlDsig)[0]!.InnerText;
    }

    private static byte[] SetValue(byte[] data, string element, string value) => Transform(data, document => document.GetElementsByTagName(element, XmlDsig)[0]!.InnerText = value);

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

        /// <summary>Gets the contents that are not a file.</summary>
        public Dictionary<Uri, Func<HttpContent>> Contents { get; } = [];

        // The lists are downloaded concurrently
        public ConcurrentQueue<Uri> Requests { get; } = [];

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Requests.Enqueue(request.RequestUri!);
            if (Contents.TryGetValue(request.RequestUri!, out var create))
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = create() });

            return Task.FromResult(Files.TryGetValue(request.RequestUri!, out var data)
                ? new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(data) }
                : new HttpResponseMessage(HttpStatusCode.NotFound));
        }
    }

    /// <summary>The content of a server that stops after some bytes: the connection is cut, or the end never comes.</summary>
    private sealed class BrokenStream(bool waits) : Stream
    {
        private bool _isStarted;

        public override bool CanRead => true;

        public override bool CanSeek => false;

        public override bool CanWrite => false;

        public override long Length => throw new NotSupportedException();

        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }

        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            if (!_isStarted)
            {
                _isStarted = true;
                buffer.Span[0] = (byte)'<';
                return 1;
            }

            if (waits)
            {
                await Task.Delay(Timeout.Infinite, cancellationToken);
            }

            throw new HttpIOException(HttpRequestError.ResponseEnded, "The response ended prematurely.");
        }

        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        public override void Flush()
        {
        }

        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

        public override void SetLength(long value) => throw new NotSupportedException();

        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }
}
