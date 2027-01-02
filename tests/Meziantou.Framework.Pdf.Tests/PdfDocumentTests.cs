using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Security.Cryptography.Pkcs;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.RegularExpressions;
using Meziantou.Framework.Imaging;
using Meziantou.Framework.Imaging.Formats;
using Meziantou.Framework.Pdf.Filters;
using Meziantou.Framework.Pdf.Fonts;
using Meziantou.Framework.Pdf.Objects;
using Meziantou.Framework.Pdf.Rendering;
using Meziantou.Framework.Pdf.TestHarness;
using Meziantou.Framework.Pdf.Writing;

namespace Meziantou.Framework.Pdf.Tests;

public sealed class PdfDocumentTests
{
    [Fact]
    public void Example_CreateDocument()
    {
        #region Pdf_CreateDocument
        var document = new PdfDocument();
        document.Information.Title = "Invoice";
        var font = PdfFont.GetStandardFont(PdfStandardFont.Helvetica);

        var page = document.Pages.Add(PdfSize.A4);
        page.CreateContentBuilder()
            .SetFillRgb(0.2, 0.4, 0.8)
            .Rectangle(50, 750, 200, 40)
            .Fill()
            .SetFillGray(0)
            .DrawText("Hello, PDF!", font, 24, 60, 700);

        using var stream = new MemoryStream();
        document.Save(stream);
        #endregion

        var read = PdfDocument.Open(stream.ToArray());
        Assert.Equal("Invoice", read.Information.Title);
        Assert.Equal("Hello, PDF!", read.Pages[0].ExtractText());
    }

    [Fact]
    public void Example_EmbeddedFont()
    {
        var fontData = File.ReadAllBytes(TestHarness.RepositoryPaths.Fonts / "noto-sans" / "NotoSans-Regular.subset.ttf");

        #region Pdf_EmbeddedFont
        // A .ttf, .otf, .ttc, .woff or .woff2 file
        var font = PdfFont.Load(fontData);

        var document = new PdfDocument();
        document.Pages.Add(PdfSize.A4).CreateContentBuilder()
            .DrawText("Office \u2014 AVATAR", font, 24, 60, 700);

        // The document embeds the glyphs it shows, with their text
        var pdf = document.ToByteArray();
        #endregion

        Assert.Equal("Office \u2014 AVATAR", PdfDocument.Open(pdf).Pages[0].ExtractText());
    }

    [Fact]
    public void Example_AdvancedGraphics()
    {
        #region Pdf_AdvancedGraphics
        var document = new PdfDocument();
        var builder = document.Pages.Add(PdfSize.A4).CreateContentBuilder();

        // A gradient from red to blue, painted in a rectangle
        var gradient = PdfShading.Axial(PdfDeviceColorSpace.Rgb, 50, 0, 250, 0,
            PdfFunction.Gradient((0, PdfColor.FromRgb(1, 0, 0)), (1, PdfColor.FromRgb(0, 0, 1))));
        builder.SaveGraphicsState()
            .Rectangle(50, 600, 200, 100).Clip().EndPath()
            .PaintShading(gradient)
            .RestoreGraphicsState();

        // A form painted twice, the second time at half opacity with the Multiply blend mode
        var logo = document.CreateForm(new PdfRectangle(0, 0, 100, 100));
        logo.CreateContentBuilder().SetFillRgb(1, 0.8, 0).Circle(50, 50, 50).Fill();
        builder.DrawForm(logo)
            .SaveGraphicsState()
            .SetGraphicsState(new PdfExtGState { FillAlpha = 0.5, BlendMode = PdfBlendMode.Multiply })
            .Translate(50, 0)
            .DrawForm(logo)
            .RestoreGraphicsState();

        // A checkerboard: a tiling pattern used as the fill color
        var checkerboard = document.CreateTilingPattern(new PdfRectangle(0, 0, 20, 20), 20, 20);
        checkerboard.CreateContentBuilder().SetFillGray(0).Rectangle(0, 0, 10, 10).Rectangle(10, 10, 10, 10).Fill();
        builder.SetFillPattern(checkerboard).Rectangle(300, 600, 200, 100).Fill();
        #endregion

        var page = PdfDocument.Open(document.ToByteArray()).Pages[0];
        Assert.Equal(["Sh1"], page.Resources!.Get<PdfDictionary>(PdfNames.Shading)!.Keys.Select(key => key.Value));
        Assert.Equal(["Fm1"], page.Resources.Get<PdfDictionary>(PdfNames.XObject)!.Keys.Select(key => key.Value));
        Assert.Equal(["P1"], page.Resources.Get<PdfDictionary>(PdfNames.Pattern)!.Keys.Select(key => key.Value));
    }

    [Fact]
    public void Example_ReadDocument()
    {
        var file = HandWrittenPdf.CreateSimple("Some text").ToArray();

        #region Pdf_ReadDocument
        var document = PdfDocument.Open(file);
        var pageCount = document.Pages.Count;
        var text = document.Pages[0].ExtractText();
        #endregion

        Assert.Equal(1, pageCount);
        Assert.Equal("Some text", text);
    }

    [Fact]
    public void Example_IncrementalUpdate()
    {
        var file = HandWrittenPdf.CreateSimple().ToArray();

        #region Pdf_IncrementalUpdate
        var document = PdfDocument.Open(file);
        document.Information.Author = "Reviewer";

        using var output = new MemoryStream();
        document.SaveIncremental(output);
        #endregion

        Assert.Equal("Reviewer", PdfDocument.Open(output.ToArray()).Information.Author);
    }

    [Fact]
    public void Example_Encryption()
    {
        #region Pdf_Encryption
        var document = new PdfDocument();
        document.Pages.Add(PdfSize.A4).CreateContentBuilder()
            .DrawText("Confidential", PdfFont.GetStandardFont(PdfStandardFont.Helvetica), 24, 60, 700);

        // AES-256 by default: the user password opens the document with the permissions, the owner password with all
        document.Encryption = new PdfEncryption("user password", "owner password")
        {
            Permissions = PdfPermissions.Print | PdfPermissions.PrintHighQuality,
        };
        var file = document.ToByteArray();

        var read = PdfDocument.Open(file, new PdfReadOptions { Password = "user password" });
        var text = read.Pages[0].ExtractText();
        var canCopy = read.Permissions.HasFlag(PdfPermissions.CopyContent);
        #endregion

        Assert.True(read.IsEncrypted);
        Assert.Equal("Confidential", text);
        Assert.False(canCopy);
        Assert.Throws<PdfPasswordException>(() => PdfDocument.Open(file));
    }

    [Theory]
    [InlineData(PdfEncryptionAlgorithm.Rc4With40BitKey, false)]
    [InlineData(PdfEncryptionAlgorithm.Rc4With128BitKey, false)]
    [InlineData(PdfEncryptionAlgorithm.AesWith128BitKey, false)]
    [InlineData(PdfEncryptionAlgorithm.AesWith128BitKey, true)]
    [InlineData(PdfEncryptionAlgorithm.AesWith256BitKey, false)]
    [InlineData(PdfEncryptionAlgorithm.AesWith256BitKey, true)]
    public void EncryptedDocumentsAreReadWithTheirPasswords(PdfEncryptionAlgorithm algorithm, bool objectStreams)
    {
        var document = new PdfDocument();
        document.Information.Title = "Secret title";
        document.Pages.Add(PdfSize.A4).CreateContentBuilder().DrawText("Secret text", PdfFont.GetStandardFont(PdfStandardFont.Helvetica), 24, 60, 700);
        document.Encryption = new PdfEncryption("user", "owner") { Algorithm = algorithm, Permissions = PdfPermissions.Print | PdfPermissions.Annotate };
        var file = document.ToByteArray(new PdfSaveOptions { UseObjectStreams = objectStreams, CompressStreams = false });

        // Neither the strings nor the streams are in clear
        var text = Encoding.Latin1.GetString(file);
        Assert.DoesNotContain("Secret", text, StringComparison.Ordinal);
        Assert.Contains("/Encrypt", text, StringComparison.Ordinal);

        var user = PdfDocument.Open(file, new PdfReadOptions { Password = "user" });
        Assert.True(user.IsEncrypted);
        Assert.Equal("Secret title", user.Information.Title);
        Assert.Equal("Secret text", user.Pages[0].ExtractText());
        Assert.Equal(PdfPermissions.Print | PdfPermissions.Annotate, user.Permissions);
        Assert.Equal(algorithm, user.Encryption!.Algorithm);
        Assert.Null(user.Encryption.UserPassword);

        var owner = PdfDocument.Open(file, new PdfReadOptions { Password = "owner" });
        Assert.Equal("Secret text", owner.Pages[0].ExtractText());
        Assert.Equal(PdfPermissions.All, owner.Permissions);

        Assert.Throws<PdfPasswordException>(() => PdfDocument.Open(file));
        Assert.Throws<PdfPasswordException>(() => PdfDocument.Open(file, new PdfReadOptions { Password = "wrong" }));
    }

    [Fact]
    public void Example_CertificateEncryption()
    {
        #region Pdf_CertificateEncryption
        // The certificate of the recipient: its public key encrypts the document, its private key opens it
        using var key = RSA.Create(2048);
        using var certificate = new CertificateRequest("CN=Recipient", key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1)
            .CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddYears(1));

        var document = new PdfDocument();
        document.Pages.Add(PdfSize.A4).CreateContentBuilder()
            .DrawText("Confidential", PdfFont.GetStandardFont(PdfStandardFont.Helvetica), 24, 60, 700);
        document.Encryption = new PdfEncryption(new PdfEncryptionRecipient(certificate));
        var file = document.ToByteArray();

        var read = PdfDocument.Open(file, new PdfReadOptions { Certificate = certificate });
        var text = read.Pages[0].ExtractText();
        #endregion

        Assert.True(read.IsEncrypted);
        Assert.True(read.Encryption!.UsesCertificates);
        Assert.Equal("Confidential", text);
        Assert.Throws<PdfPasswordException>(() => PdfDocument.Open(file));
    }

    [Fact]
    public void Example_CertificateEncryptionRecipients()
    {
        using var managerKey = RSA.Create(2048);
        using var managerCertificate = new CertificateRequest("CN=Manager", managerKey, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1).CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddYears(1));
        using var reviewerKey = RSA.Create(2048);
        using var reviewerCertificate = new CertificateRequest("CN=Reviewer", reviewerKey, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1).CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddYears(1));
        var managerFile = Path.Combine(AppContext.BaseDirectory, "manager-" + Guid.NewGuid().ToString("N") + ".cer");
        var reviewerFile = Path.Combine(AppContext.BaseDirectory, "reviewer-" + Guid.NewGuid().ToString("N") + ".cer");
        File.WriteAllBytes(managerFile, managerCertificate.Export(X509ContentType.Cert));
        File.WriteAllBytes(reviewerFile, reviewerCertificate.Export(X509ContentType.Cert));
        try
        {
            var document = new PdfDocument();
            document.Pages.Add(PdfSize.A4);

            #region Pdf_CertificateEncryptionRecipients
            // The certificates, without their private keys, are enough to encrypt the document
            using var manager = X509CertificateLoader.LoadCertificateFromFile(managerFile);
            using var reviewer = X509CertificateLoader.LoadCertificateFromFile(reviewerFile);

            // Each recipient has its own permissions; those of the encryption apply to the others
            document.Encryption = new PdfEncryption(
                new PdfEncryptionRecipient(manager),
                new PdfEncryptionRecipient(reviewer) { Permissions = PdfPermissions.Print })
            {
                Algorithm = PdfEncryptionAlgorithm.AesWith256BitKey,
            };
            var file = document.ToByteArray();
            #endregion

            Assert.Equal(PdfPermissions.All, PdfDocument.Open(file, new PdfReadOptions { Certificate = managerCertificate }).Permissions);
            Assert.Equal(PdfPermissions.Print, PdfDocument.Open(file, new PdfReadOptions { Certificate = reviewerCertificate }).Permissions);
            Assert.Throws<PdfPasswordException>(() => PdfDocument.Open(file, new PdfReadOptions { Certificate = manager }));
        }
        finally
        {
            File.Delete(managerFile);
            File.Delete(reviewerFile);
        }
    }

    [Theory]
    [InlineData(PdfEncryptionAlgorithm.Rc4With40BitKey, false, true)]
    [InlineData(PdfEncryptionAlgorithm.Rc4With128BitKey, false, true)]
    [InlineData(PdfEncryptionAlgorithm.AesWith128BitKey, false, true)]
    [InlineData(PdfEncryptionAlgorithm.AesWith128BitKey, true, false)]
    [InlineData(PdfEncryptionAlgorithm.AesWith256BitKey, false, false)]
    [InlineData(PdfEncryptionAlgorithm.AesWith256BitKey, true, true)]
    public void CertificateEncryptedDocumentsAreReadWithTheirCertificates(PdfEncryptionAlgorithm algorithm, bool objectStreams, bool encryptMetadata)
    {
        using var recipient1 = LoadPubSecCertificate("recipient1");
        using var recipient2 = LoadPubSecCertificate("recipient2");
        using var other = LoadPubSecCertificate("other");
        var document = new PdfDocument();
        document.Information.Title = "Secret title";
        document.Pages.Add(PdfSize.A4).CreateContentBuilder().DrawText("Secret text", PdfFont.GetStandardFont(PdfStandardFont.Helvetica), 24, 60, 700);
        document.Encryption = new PdfEncryption(new PdfEncryptionRecipient(recipient1), new PdfEncryptionRecipient(recipient2) { Permissions = PdfPermissions.Print | PdfPermissions.Annotate })
        {
            Algorithm = algorithm,
            EncryptMetadata = encryptMetadata,
        };
        var file = document.ToByteArray(new PdfSaveOptions { UseObjectStreams = objectStreams, CompressStreams = false });

        var text = Encoding.Latin1.GetString(file);
        Assert.DoesNotContain("Secret", text, StringComparison.Ordinal);
        Assert.Contains("/Adobe.PubSec", text, StringComparison.Ordinal);

        var first = PdfDocument.Open(file, new PdfReadOptions { Certificate = recipient1 });
        Assert.True(first.IsEncrypted);
        Assert.Equal("Secret title", first.Information.Title);
        Assert.Equal("Secret text", first.Pages[0].ExtractText());
        Assert.Equal(PdfPermissions.All, first.Permissions);
        Assert.Equal(algorithm, first.Encryption!.Algorithm);
        Assert.Equal(encryptMetadata, first.Encryption.EncryptMetadata);
        Assert.True(first.Encryption.UsesCertificates);

        var second = PdfDocument.Open(file, new PdfReadOptions { Certificate = recipient2 });
        Assert.Equal("Secret text", second.Pages[0].ExtractText());
        Assert.Equal(PdfPermissions.Print | PdfPermissions.Annotate, second.Permissions);

        Assert.Throws<PdfPasswordException>(() => PdfDocument.Open(file));
        Assert.Throws<PdfPasswordException>(() => PdfDocument.Open(file, new PdfReadOptions { Certificate = other }));
        Assert.Throws<PdfPasswordException>(() => PdfDocument.Open(file, new PdfReadOptions { Password = "owner" }));

        // A full and an incremental save keep the keys of the file
        var saved = PdfDocument.Open(first.ToByteArray(), new PdfReadOptions { Certificate = recipient2 });
        Assert.Equal("Secret text", saved.Pages[0].ExtractText());
        Assert.Equal(PdfPermissions.Print | PdfPermissions.Annotate, saved.Permissions);
        first.Information.Title = "Updated title";
        using var update = new MemoryStream();
        first.SaveIncremental(update);
        var updated = PdfDocument.Open(update.ToArray(), new PdfReadOptions { Certificate = recipient2 });
        Assert.Equal("Updated title", updated.Information.Title);
    }

    [Theory]
    [InlineData("pyhanko-aes256.pdf", PdfEncryptionAlgorithm.AesWith256BitKey)]
    [InlineData("pyhanko-aes256-nomac.pdf", PdfEncryptionAlgorithm.AesWith256BitKey)]
    [InlineData("pyhanko-aes128.pdf", PdfEncryptionAlgorithm.AesWith128BitKey)]
    [InlineData("pyhanko-rc4-128.pdf", PdfEncryptionAlgorithm.Rc4With128BitKey)]
    [InlineData("pyhanko-rc4-40-legacy.pdf", PdfEncryptionAlgorithm.Rc4With40BitKey)]
    [InlineData("pyhanko-two-recipients.pdf", PdfEncryptionAlgorithm.AesWith256BitKey)]
    public void CertificateEncryptedDocumentsOfOtherWritersAreDecrypted(string name, PdfEncryptionAlgorithm algorithm)
    {
        using var recipient1 = LoadPubSecCertificate("recipient1");
        using var other = LoadPubSecCertificate("other");
        using var withoutPrivateKey = X509CertificateLoader.LoadCertificate(recipient1.Export(X509ContentType.Cert));
        var file = File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "TestData", "PubSec", name));

        var document = PdfDocument.Open(file, new PdfReadOptions { Certificate = recipient1 });
        Assert.True(document.IsEncrypted);
        Assert.True(document.Encryption!.UsesCertificates);
        Assert.Equal(algorithm, document.Encryption.Algorithm);
        Assert.Equal(PdfPermissions.All, document.Permissions);
        Assert.Equal("Hello, World", document.Pages[0].ExtractText());

        Assert.Throws<PdfPasswordException>(() => PdfDocument.Open(file));
        Assert.Throws<PdfPasswordException>(() => PdfDocument.Open(file, new PdfReadOptions { Certificate = other }));
        Assert.Throws<PdfPasswordException>(() => PdfDocument.Open(file, new PdfReadOptions { Certificate = withoutPrivateKey }));

        // The document is saved again with the keys of the file
        Assert.Equal("Hello, World", PdfDocument.Open(document.ToByteArray(), new PdfReadOptions { Certificate = recipient1 }).Pages[0].ExtractText());
    }

    [Fact]
    public void TheRecipientsOfOtherWritersHaveTheirPermissions()
    {
        using var recipient2 = LoadPubSecCertificate("recipient2");
        var file = File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "TestData", "PubSec", "pyhanko-two-recipients.pdf"));

        var document = PdfDocument.Open(file, new PdfReadOptions { Certificate = recipient2 });
        Assert.Equal("Hello, World", document.Pages[0].ExtractText());
        Assert.Equal(PdfPermissions.Print, document.Permissions);
    }

    [Fact]
    public void TheMetadataOfOtherWritersCanBeInClear()
    {
        using var recipient1 = LoadPubSecCertificate("recipient1");
        var file = File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "TestData", "PubSec", "pyhanko-metadata-in-clear.pdf"));
        Assert.Contains("<x:xmpmeta", Encoding.Latin1.GetString(file), StringComparison.Ordinal);

        var document = PdfDocument.Open(file, new PdfReadOptions { Certificate = recipient1 });
        Assert.False(document.Encryption!.EncryptMetadata);
        Assert.Equal("Hello, World", document.Pages[0].ExtractText());
        Assert.Contains("<x:xmpmeta", Encoding.UTF8.GetString(document.GetXmpMetadata()!), StringComparison.Ordinal);
    }

    [Fact]
    public void KeyAgreementRecipientsAreNotSupported()
    {
        using var certificate = X509CertificateLoader.LoadPkcs12FromFile(Path.Combine(AppContext.BaseDirectory, "TestData", "PubSec", "ec.pfx"), "test");
        var file = File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "TestData", "PubSec", "pyhanko-ec.pdf"));

        var exception = Assert.Throws<UnsupportedPdfFeatureException>(() => PdfDocument.Open(file, new PdfReadOptions { Certificate = certificate }));
        Assert.Contains("RSA key transport", exception.Message, StringComparison.Ordinal);
        Assert.Throws<ArgumentException>("certificate", () => new PdfEncryptionRecipient(certificate));
    }

    [Theory]
    [InlineData("2.16.840.1.101.3.4.1.42")] // AES-256
    [InlineData("1.2.840.113549.3.7")] // Triple DES
    [InlineData("1.3.14.3.2.7")] // DES
    public void AKeyOfAnInvalidLengthIsReportedAsAPassword(string algorithm)
    {
        using var certificate = LoadPubSecCertificate("recipient1");
        using var publicKey = certificate.GetRSAPublicKey()!;
        var cms = new EnvelopedCms(new ContentInfo(new byte[24]), new System.Security.Cryptography.Pkcs.AlgorithmIdentifier(new Oid(algorithm)));
        cms.Encrypt(new CmsRecipient(certificate));
        var content = cms.Encode();
        var read = new EnvelopedCms();
        read.Decode(content);
        var offset = content.AsSpan().IndexOf(read.RecipientInfos[0].EncryptedKey);

        Assert.True(Open().IsEncrypted);
        foreach (var length in (int[])[0, 1, 7, 11, 40, 200])
        {
            publicKey.Encrypt(new byte[length], RSAEncryptionPadding.Pkcs1).CopyTo(content, offset);
            Assert.Throws<PdfPasswordException>(() => Open());
        }

        PdfDocument Open()
        {
            var file = HandWrittenPdf.CreateSimple();
            file.Trailer = "<< /Size {size} /Root 1 0 R /Encrypt << /Filter /Adobe.PubSec /SubFilter /adbe.pkcs7.s4 /V 2 /R 3 /Length 128 /Recipients [<" + Convert.ToHexString(content) + ">] >> >>";
            return PdfDocument.Open(file.ToArray(), new PdfReadOptions { Certificate = certificate });
        }
    }

    [Fact]
    public void TheEncryptionNeedsARecipient()
    {
        Assert.Throws<ArgumentException>("recipients", () => new PdfEncryption(Array.Empty<PdfEncryptionRecipient>()));
        Assert.Throws<ArgumentException>("recipients", () => new PdfEncryption([null!]));
    }

    private static X509Certificate2 LoadPubSecCertificate(string name) => X509CertificateLoader.LoadPkcs12FromFile(Path.Combine(AppContext.BaseDirectory, "TestData", "PubSec", name + ".pfx"), "test");

    [Fact]
    public void TheEncryptionOfADocumentReadIsKeptReplacedOrRemoved()
    {
        var document = new PdfDocument();
        document.Pages.Add(PdfSize.A4).CreateContentBuilder().DrawText("Text", PdfFont.GetStandardFont(PdfStandardFont.Helvetica), 24, 60, 700);
        document.Encryption = new PdfEncryption("", "owner") { Algorithm = PdfEncryptionAlgorithm.AesWith128BitKey };
        var file = document.ToByteArray();

        // A full save keeps the keys of the file; an incremental update encrypts its objects with them
        var read = PdfDocument.Open(file);
        read.Information.Title = "Updated";
        var kept = PdfDocument.Open(read.ToByteArray(), new PdfReadOptions { Password = "owner" });
        Assert.True(kept.IsEncrypted);
        Assert.Equal("Updated", kept.Information.Title);
        Assert.Equal(PdfEncryptionAlgorithm.AesWith128BitKey, kept.Encryption!.Algorithm);

        using var update = new MemoryStream();
        read.SaveIncremental(update);
        var updated = PdfDocument.Open(update.ToArray());
        Assert.True(updated.IsEncrypted);
        Assert.Equal("Updated", updated.Information.Title);
        Assert.Equal("Text", updated.Pages[0].ExtractText());

        // The encryption can be replaced or removed by a full save only
        read.Encryption = new PdfEncryption("new", "");
        Assert.Throws<InvalidOperationException>(() => read.SaveIncremental(new MemoryStream()));
        var replaced = PdfDocument.Open(read.ToByteArray(), new PdfReadOptions { Password = "new" });
        Assert.Equal(PdfEncryptionAlgorithm.AesWith256BitKey, replaced.Encryption!.Algorithm);
        Assert.Equal(PdfVersion.Pdf20, replaced.Version);

        read.Encryption = null;
        var removed = PdfDocument.Open(read.ToByteArray());
        Assert.False(removed.IsEncrypted);
        Assert.Null(removed.Encryption);
        Assert.Equal("Text", removed.Pages[0].ExtractText());
    }

    [Fact]
    public void ExplicitCryptFiltersOfStreamsAreHonored()
    {
        // An AES-128 file with an empty user password, and an update written by hand with streams that name their crypt
        // filter (7.4.10, 7.6.6): the Identity filter, explicit or by default, and RC4, a filter of the encryption
        // dictionary that is not the default. The RC4 stream is encrypted here with the algorithms 1 and 2 of 7.6.3 and
        // 7.6.4.3, independently of the security handler
        var document = new PdfDocument();
        document.Pages.Add(PdfSize.A4);
        document.Encryption = new PdfEncryption("", "owner") { Algorithm = PdfEncryptionAlgorithm.AesWith128BitKey };
        var original = document.ToByteArray(new PdfSaveOptions { UseObjectStreams = false });
        var read = PdfDocument.Open(original);
        var encryption = (PdfDictionary)read.Objects.Resolve((PdfReference)read.Trailer[PdfNames.Encrypt]!);
        var owner = encryption.Get<PdfString>(PdfName.Create("O"))!.Bytes.ToArray();
        var user = encryption.Get<PdfString>(PdfName.Create("U"))!.Bytes.ToArray();
        var permissions = (int)encryption.GetInteger(PdfName.Create("P"));
        var id = ((PdfString)read.Trailer.Get<PdfArray>(PdfNames.ID)!.GetResolved(0)).Bytes.ToArray();
        var fileKey = ComputeRevision4FileKey(owner, permissions, id);

        var first = read.Objects.MaxObjectNumber + 1;
        var rc4Data = Encoding.Latin1.GetString(Rc4(ComputeObjectKey(fileKey, first + 2), "RC4 filter"u8.ToArray()));
        var encrypt = "<< /Filter /Standard /V 4 /R 4 /Length 128 /CF << /StdCF << /AuthEvent /DocOpen /CFM /AESV2 /Length 16 >> /Second << /CFM /V2 /Length 16 >> >> /StmF /StdCF /StrF /StdCF"
            + " /O <" + Convert.ToHexString(owner) + "> /U <" + Convert.ToHexString(user) + "> /P " + permissions.ToString(CultureInfo.InvariantCulture) + " >>";
        var updated = HandWrittenPdf.AppendUpdate(original,
            [
                (first, HandWrittenPdf.Stream("Identity", " /Filter /Crypt /DecodeParms << /Type /CryptFilterDecodeParms /Name /Identity >>")),
                (first + 1, HandWrittenPdf.Stream("Default name", " /Filter /Crypt")),
                (first + 2, HandWrittenPdf.Stream(rc4Data, " /Filter /Crypt /DecodeParms << /Name /Second >>")),
                (first + 3, HandWrittenPdf.Stream("48656C6C6F>", " /Filter [/Crypt /ASCIIHexDecode] /DecodeParms [<< /Name /Identity >> null]")),
                (first + 4, encrypt),
            ],
            string.Create(CultureInfo.InvariantCulture, $"<< /Size {first + 5} /Root {((PdfReference)read.Trailer[PdfNames.Root]!).ObjectNumber} 0 R /Encrypt {first + 4} 0 R /ID [<{Convert.ToHexString(id)}> <{Convert.ToHexString(id)}>] /Prev {{prev}} >>"));

        var result = PdfDocument.Open(updated);
        Assert.True(result.IsEncrypted);
        var streams = new PdfArray();
        for (var number = first; number < first + 4; number++)
        {
            Assert.True(result.Objects.TryGetReference(number, out var reference));
            streams.Add(reference);
        }

        Assert.Equal(["Identity", "Default name", "RC4 filter", "Hello"], GetTexts(streams));

        // A full save with the keys of the file keeps the crypt filters of the streams
        result.Catalog[PdfName.Create("Streams")] = streams;
        var saved = PdfDocument.Open(result.ToByteArray());
        Assert.Equal(["Identity", "Default name", "RC4 filter", "Hello"], GetTexts(saved.Catalog.Get<PdfArray>(PdfName.Create("Streams"))!));

        static string[] GetTexts(PdfArray streams) => [.. streams.Select(item => Encoding.Latin1.GetString(((PdfStream)PdfReference.ResolveIfReference(item)).GetDecodedData()))];
    }

    [Theory]
    [InlineData(PdfEncryptionAlgorithm.Rc4With40BitKey)]
    [InlineData(PdfEncryptionAlgorithm.Rc4With128BitKey)]
    [InlineData(PdfEncryptionAlgorithm.AesWith128BitKey)]
    [InlineData(PdfEncryptionAlgorithm.AesWith256BitKey)]
    public void TheEncryptionOfAnotherDocumentKeepsItsPasswordsAndItsPermissions(PdfEncryptionAlgorithm algorithm)
    {
        var document = new PdfDocument();
        document.Pages.Add(PdfSize.A4).CreateContentBuilder().DrawText("Text", PdfFont.GetStandardFont(PdfStandardFont.Helvetica), 24, 60, 700);
        document.Information.Title = "Title";
        document.Encryption = new PdfEncryption("user", "owner") { Algorithm = algorithm, Permissions = PdfPermissions.Print };
        var file = document.ToByteArray();
        foreach (var password in new[] { "user", "owner" })
        {
            var source = PdfDocument.Open(file, new PdfReadOptions { Password = password });

            // A new document, a document read from a file, and an encrypted document read from a file
            var merged = new PdfDocument();
            merged.Pages.Add(source.Pages[0]);
            merged.Information.Title = "Title";
            Check(merged, source);
            merged.Encryption = null;
            Check(PdfDocument.Open(merged.ToByteArray()), source);
            merged.Encryption = new PdfEncryption("other", "other owner") { Algorithm = PdfEncryptionAlgorithm.AesWith128BitKey };
            Check(PdfDocument.Open(merged.ToByteArray(), new PdfReadOptions { Password = "other" }), source);

            // The document of the encryption with another identifier
            source.Trailer[PdfNames.ID] = new PdfArray(PdfString.FromText("new"), PdfString.FromText("new"));
            Check(source, source);
        }

        void Check(PdfDocument target, PdfDocument source)
        {
            target.Encryption = source.Encryption;
            var saved = target.ToByteArray();
            foreach (var password in new[] { "user", "owner" })
            {
                var read = PdfDocument.Open(saved, new PdfReadOptions { Password = password });
                Assert.False(read.IsRepaired);
                Assert.Equal(algorithm, read.Encryption!.Algorithm);
                Assert.Equal(PdfPermissions.Print, read.Encryption.Permissions);
                Assert.Equal("Title", read.Information.Title);
                Assert.Equal("Text", read.Pages[0].ExtractText());
                Assert.Equal("Title", PdfDocument.Open(read.ToByteArray(), new PdfReadOptions { Password = password }).Information.Title);
            }

            Assert.Throws<PdfPasswordException>(() => PdfDocument.Open(saved, new PdfReadOptions { Password = "wrong" }));
        }
    }

    [Theory]
    [InlineData(PdfEncryptionAlgorithm.Rc4With40BitKey)]
    [InlineData(PdfEncryptionAlgorithm.Rc4With128BitKey)]
    [InlineData(PdfEncryptionAlgorithm.AesWith128BitKey)]
    [InlineData(PdfEncryptionAlgorithm.AesWith256BitKey)]
    public void ANewEncryptionEncryptsTheStreamsThatAreNotEncryptedInTheSource(PdfEncryptionAlgorithm algorithm)
    {
        var file = new HandWrittenPdf()
            .Add(1, "<< /Type /Catalog /Pages 2 0 R /Metadata 4 0 R /Streams [6 0 R 7 0 R 8 0 R 9 0 R] >>")
            .Add(2, "<< /Type /Pages /Kids [3 0 R] /Count 1 >>")
            .Add(3, "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 100 100] /Contents 5 0 R >>")
            .Add(4, HandWrittenPdf.Stream("<x>clear 4</x>", " /Type /Metadata /Subtype /XML /Filter [/Crypt] /DecodeParms [<< /Type /CryptFilterDecodeParms /Name /Identity >>]"))
            .Add(5, HandWrittenPdf.Stream("% clear 5", " /Filter /Crypt"))
            .Add(6, HandWrittenPdf.Stream("636C6561722036>", " /Filter [/Crypt /ASCIIHexDecode] /DecodeParms [<< /Name /Identity >> null]"))
            .Add(7, HandWrittenPdf.Stream("clear 7", " /Type /XRef"))
            .Add(8, HandWrittenPdf.Stream("clear 8", " /Filter 10 0 R /DecodeParms << /Name /Identity >>"))
            .Add(9, HandWrittenPdf.Stream("clear 9", " /Filter /Crypt /DecodeParms << /Name /Unknown >>"))
            .Add(10, "[/Crypt]")
            .ToArray();
        string[] expected = ["clear 6", "clear 7", "clear 8", "clear 9"];
        var encryption = new PdfEncryption("user", "owner") { Algorithm = algorithm };

        foreach (var seekable in new[] { false, true })
        {
            var document = seekable ? PdfDocument.OpenSeekable(new MemoryStream(file)) : PdfDocument.Open(file);
            document.Encryption = encryption;
            var read = CheckEncrypted(document);
            Assert.Equal("<x>clear 4</x>", GetText(read.Catalog.GetResolved(PdfNames.Metadata)));
            Assert.Equal(expected, read.Catalog.Get<PdfArray>(PdfName.Create("Streams"))!.Select(GetText));

            // The encryption of another document does not have the crypt filters either
            document.Encryption = read.Encryption;
            CheckEncrypted(document);
        }

        // An imported page
        var target = new PdfDocument { Encryption = encryption };
        target.Pages.Add(PdfDocument.Open(file).Pages[0]);
        CheckEncrypted(target);

        // Without encryption, no filter names a crypt filter
        var plain = Encoding.Latin1.GetString(PdfDocument.Open(file).ToByteArray(new PdfSaveOptions { UseObjectStreams = false }));
        Assert.Contains("clear 9", plain);
        Assert.DoesNotContain("/Crypt", plain);

        static PdfDocument CheckEncrypted(PdfDocument document)
        {
            var saved = document.ToByteArray(new PdfSaveOptions { CompressStreams = false });
            var text = Encoding.Latin1.GetString(saved);
            Assert.DoesNotContain("clear", text);
            Assert.DoesNotContain("636C656172", text);
            var read = PdfDocument.Open(saved, new PdfReadOptions { Password = "user" });
            Assert.Equal("% clear 5", GetText(read.Pages[0].Dictionary.GetResolved(PdfNames.Contents)));
            return read;
        }

        static string GetText(PdfObject? value) => Encoding.Latin1.GetString(((PdfStream)PdfReference.ResolveIfReference(value!)).GetDecodedData());
    }

    /// <summary>Algorithm 2 (7.6.4.3.2) for an empty user password and a 128-bit key of revision 4.</summary>
    private static byte[] ComputeRevision4FileKey(byte[] owner, int permissions, byte[] id)
    {
        byte[] padding = [0x28, 0xBF, 0x4E, 0x5E, 0x4E, 0x75, 0x8A, 0x41, 0x64, 0x00, 0x4E, 0x56, 0xFF, 0xFA, 0x01, 0x08, 0x2E, 0x2E, 0x00, 0xB6, 0xD0, 0x68, 0x3E, 0x80, 0x2F, 0x0C, 0xA9, 0xFE, 0x64, 0x53, 0x69, 0x7A];
        var input = padding.Concat(owner.Take(32)).Concat(BitConverter.GetBytes(permissions)).Concat(id).ToArray();
        var hash = System.Security.Cryptography.MD5.HashData(input);
        for (var i = 0; i < 50; i++)
        {
            hash = System.Security.Cryptography.MD5.HashData(hash.AsSpan(0, 16));
        }

        return hash[..16];
    }

    /// <summary>Algorithm 1 (7.6.3.3): the RC4 key of an object of generation 0.</summary>
    private static byte[] ComputeObjectKey(byte[] fileKey, int number)
    {
        return System.Security.Cryptography.MD5.HashData([.. fileKey, (byte)number, (byte)(number >> 8), (byte)(number >> 16), 0, 0]);
    }

    private static byte[] Rc4(byte[] key, byte[] data)
    {
        var state = Enumerable.Range(0, 256).Select(i => (byte)i).ToArray();
        for (int i = 0, j = 0; i < 256; i++)
        {
            j = (j + state[i] + key[i % key.Length]) & 0xFF;
            (state[i], state[j]) = (state[j], state[i]);
        }

        var result = new byte[data.Length];
        for (int k = 0, i = 0, j = 0; k < data.Length; k++)
        {
            i = (i + 1) & 0xFF;
            j = (j + state[i]) & 0xFF;
            (state[i], state[j]) = (state[j], state[i]);
            result[k] = (byte)(data[k] ^ state[(state[i] + state[j]) & 0xFF]);
        }

        return result;
    }

    [Fact]
    public void AnEncryptedDocumentRepairedForItsCatalogIsWrittenWithItsKeys()
    {
        var document = new PdfDocument();
        document.Pages.Add(PdfSize.A4).CreateContentBuilder().DrawText("Text", PdfFont.GetStandardFont(PdfStandardFont.Helvetica), 24, 60, 700);
        document.Encryption = new PdfEncryption("", "owner") { Algorithm = PdfEncryptionAlgorithm.AesWith128BitKey };
        var file = Encoding.Latin1.GetString(document.ToByteArray(new PdfSaveOptions { UseObjectStreams = false }));

        // The trailer has the encryption and the identifier, but its /Root is missing: the repair finds the catalog
        var root = file.LastIndexOf("/Root ", StringComparison.Ordinal);
        var damaged = Encoding.Latin1.GetBytes(file[..root] + "/Root 99" + file[file.IndexOf(" ", root + 6, StringComparison.Ordinal)..]);
        var read = PdfDocument.Open(damaged);
        Assert.True(read.IsRepaired);
        Assert.True(read.IsEncrypted);
        Assert.Equal("Text", read.Pages[0].ExtractText());

        var written = PdfDocument.Open(read.ToByteArray());
        Assert.True(written.IsEncrypted);
        Assert.Equal("Text", written.Pages[0].ExtractText());
    }

    [Fact]
    public void AStreamInTheEncryptionDictionaryIsNotWrittenInIt()
    {
        var document = new PdfDocument();
        document.Pages.Add(PdfSize.A4).CreateContentBuilder().DrawText("Text", PdfFont.GetStandardFont(PdfStandardFont.Helvetica), 24, 60, 700);
        document.Encryption = new PdfEncryption("", "owner") { Algorithm = PdfEncryptionAlgorithm.AesWith256BitKey };
        var file = Encoding.Latin1.GetString(document.ToByteArray(new PdfSaveOptions { UseObjectStreams = false }));

        // An entry of the encryption dictionary refers to the content stream, which cannot be a direct object
        var contents = file.IndexOf("/Contents ", StringComparison.Ordinal) + "/Contents ".Length;
        var reference = file[contents..file.IndexOf(" R", contents, StringComparison.Ordinal)] + " R";
        var filter = file.IndexOf("/Filter /Standard", StringComparison.Ordinal);
        var read = PdfDocument.Open(Encoding.Latin1.GetBytes(file[..filter] + "/Extra " + reference + " " + file[filter..]));

        var bytes = read.ToByteArray(new PdfSaveOptions { UseObjectStreams = false });
        Assert.Contains("/Extra null", Encoding.Latin1.GetString(bytes), StringComparison.Ordinal);
        var written = PdfDocument.Open(bytes);
        Assert.True(written.IsEncrypted);
        Assert.Single(written.Pages);
    }

    [Fact]
    public void TamperedPermissionsOfRevision6AreNotTrusted()
    {
        // /P is outside the encryption: revision 6 repeats it in /Perms, encrypted with the file key
        var document = new PdfDocument();
        document.Pages.Add(PdfSize.A4);
        document.Encryption = new PdfEncryption("", "owner") { Permissions = PdfPermissions.Print };
        var file = Encoding.Latin1.GetString(document.ToByteArray(new PdfSaveOptions { UseObjectStreams = false }));
        Assert.Contains("/P -3900", file, StringComparison.Ordinal);

        var read = PdfDocument.Open(Encoding.Latin1.GetBytes(file.Replace("/P -3900", "/P -0001", StringComparison.Ordinal)));

        Assert.Equal(PdfPermissions.None, read.Permissions);
        Assert.Equal(PdfPermissions.Print, PdfDocument.Open(Encoding.Latin1.GetBytes(file)).Permissions);
    }

    [Fact]
    public void ThePasswordsOfTheLegacyAlgorithmsArePdfDocEncoded()
    {
        var document = new PdfDocument();
        document.Pages.Add(PdfSize.A4);
        document.Encryption = new PdfEncryption("中文", "owner") { Algorithm = PdfEncryptionAlgorithm.AesWith128BitKey };

        Assert.Throws<ArgumentException>(() => document.ToByteArray());
    }

    [Fact]
    public void AMissingKeyLengthIsRecovered()
    {
        // Revision 3 without /Length is a 40-bit key; some writers omit it for a 128-bit key. The entry is renamed in
        // place, so that the offsets of the file do not change.
        var document = new PdfDocument();
        document.Pages.Add(PdfSize.A4).CreateContentBuilder().DrawText("Text", PdfFont.GetStandardFont(PdfStandardFont.Helvetica), 24, 60, 700);
        document.Encryption = new PdfEncryption("", "owner") { Algorithm = PdfEncryptionAlgorithm.Rc4With128BitKey };
        var file = Encoding.Latin1.GetString(document.ToByteArray(new PdfSaveOptions { UseObjectStreams = false }));
        Assert.Contains("/Length 128", file, StringComparison.Ordinal);

        var read = PdfDocument.Open(Encoding.Latin1.GetBytes(file.Replace("/Length 128", "/Wength 128", StringComparison.Ordinal)));

        Assert.Equal("Text", read.Pages[0].ExtractText());
    }

    [Fact]
    public void TheMetadataCanBeLeftInClear()
    {
        var document = new PdfDocument();
        document.Information.Title = "Visible";
        document.UpdateXmpMetadata();
        document.Encryption = new PdfEncryption("user", "owner") { EncryptMetadata = false };

        var file = document.ToByteArray();

        Assert.Contains("<x:xmpmeta", Encoding.Latin1.GetString(file), StringComparison.Ordinal);
        var read = PdfDocument.Open(file, new PdfReadOptions { Password = "user" });
        Assert.False(read.Encryption!.EncryptMetadata);
        Assert.Contains("Visible", Encoding.UTF8.GetString(read.GetXmpMetadata()!), StringComparison.Ordinal);
        Assert.Equal("Visible", read.Information.Title);
    }

    [Fact]
    public void PasswordsOfRevision6AreNormalized()
    {
        // SASLprep: the ligature U+FB01 is "fi", and the soft hyphen is removed
        var document = new PdfDocument();
        document.Pages.Add(PdfSize.A4);
        document.Encryption = new PdfEncryption("\uFB01le\u00AD", "");

        var file = document.ToByteArray();

        Assert.True(PdfDocument.Open(file, new PdfReadOptions { Password = "file" }).IsEncrypted);
    }

    [Fact]
    public void PasswordsOfRevision6AreTruncatedTo127Bytes()
    {
        // The 127th byte is the first byte of "é" (C3 A9): it is kept, so "è" (C3 A8) gives the same key and the
        // password without the character does not
        var prefix = new string('a', 126);
        var document = new PdfDocument();
        document.Pages.Add(PdfSize.A4);
        document.Encryption = new PdfEncryption(prefix + "é", "owner");

        var file = document.ToByteArray();

        Assert.True(PdfDocument.Open(file, new PdfReadOptions { Password = prefix + "è" }).IsEncrypted);
        Assert.Throws<PdfPasswordException>(() => PdfDocument.Open(file, new PdfReadOptions { Password = prefix }));
    }

    [Fact]
    public void TheVersionOfTheEncryptionCannotBeLowered()
    {
        var document = new PdfDocument();
        document.Pages.Add(PdfSize.A4);
        document.Encryption = new PdfEncryption("", "owner");

        Assert.Throws<InvalidOperationException>(() => document.ToByteArray(new PdfSaveOptions { Version = PdfVersion.Pdf17 }));
    }

    [Fact]
    public void Example_TaggedDocument()
    {
        var fontData = File.ReadAllBytes(TestHarness.RepositoryPaths.Fonts / "noto-sans" / "NotoSans-Regular.subset.ttf");

        #region Pdf_TaggedDocument
        var font = PdfFont.Load(fontData);
        var document = new PdfDocument
        {
            PdfAConformance = PdfAConformance.PdfA2A,
            PdfUAConformance = PdfUAConformance.PdfUA1,
            Language = "en-US",
        };
        document.Information.Title = "Annual report";

        // The logical structure: a heading, a paragraph and a figure in a Document element
        var root = document.StructureTree.AddElement("Document");
        var heading = root.AddElement("H1");
        var paragraph = root.AddElement("P");
        var figure = root.AddElement("Figure");
        figure.AlternateDescription = "A blue square";

        // The content of each element, and the page number as an artifact
        document.Pages.Add(PdfSize.A4).CreateContentBuilder()
            .BeginStructureElement(heading).DrawText("AVATAR", font, 24, 60, 760).EndMarkedContent()
            .BeginStructureElement(paragraph).DrawText("Office", font, 12, 60, 720).EndMarkedContent()
            .BeginStructureElement(figure).SetFillRgb(0, 0, 1).Rectangle(60, 600, 100, 100).Fill().EndMarkedContent()
            .BeginArtifact(PdfArtifactType.Pagination).DrawText("1", font, 10, 300, 40).EndMarkedContent();

        var pdf = document.ToByteArray();
        #endregion

        var read = PdfDocument.Open(pdf);
        var element = Assert.Single(read.StructureTree.Elements);
        Assert.Equal("Document", element.Type);
        Assert.Equal(["H1", "P", "Figure"], element.Children.Select(child => child.Type));
        Assert.Equal("A blue square", element.Children[2].AlternateDescription);
        Assert.Equal("en-US", read.Language);
        var xmp = Encoding.UTF8.GetString(read.GetXmpMetadata()!);
        Assert.Contains("<pdfaid:part>2</pdfaid:part>", xmp, StringComparison.Ordinal);
        Assert.Contains("<pdfaid:conformance>A</pdfaid:conformance>", xmp, StringComparison.Ordinal);
        Assert.Contains("<pdfuaid:part>1</pdfuaid:part>", xmp, StringComparison.Ordinal);
        Assert.Contains("<pdfaSchema:prefix>pdfuaid</pdfaSchema:prefix>", xmp, StringComparison.Ordinal);
    }

    [Fact]
    public void Example_PdfA()
    {
        var fontData = File.ReadAllBytes(TestHarness.RepositoryPaths.Fonts / "noto-sans" / "NotoSans-Regular.subset.ttf");

        #region Pdf_PdfA
        // PDF/A embeds the fonts: the standard 14 fonts cannot be used
        var font = PdfFont.Load(fontData);
        var document = new PdfDocument { PdfAConformance = PdfAConformance.PdfA2B };
        document.Information.Title = "Archived";
        document.Pages.Add(PdfSize.A4).CreateContentBuilder().DrawText("Office", font, 24, 60, 700);

        // The save adds the sRGB output intent and the PDF/A identification of the XMP metadata
        var pdf = document.ToByteArray();
        #endregion

        var read = PdfDocument.Open(pdf);
        var intent = Assert.IsType<PdfDictionary>(read.Catalog.Get<PdfArray>(PdfName.Create("OutputIntents"))!.GetResolved(0));
        Assert.Equal("GTS_PDFA1", intent.GetName(PdfNames.S)!.Value);
        Assert.Contains("<pdfaid:conformance>B</pdfaid:conformance>", Encoding.UTF8.GetString(read.GetXmpMetadata()!), StringComparison.Ordinal);
        Assert.Equal(PdfVersion.Pdf17, read.Version);
    }

    /// <summary>
    /// A document that is not PDF/A: Helvetica not embedded, JavaScript that opens it and additional actions on its
    /// page, a content stream encoded with LZWDecode, a square annotation without appearance, and XMP metadata.
    /// </summary>
    internal static byte[] CreateDocumentToConvert()
    {
        var content = "BT /F1 24 Tf 72 700 Td (Hello, archive) Tj ET 0 0 1 rg 72 600 100 50 re f"u8.ToArray();
        var lzw = Meziantou.Framework.Pdf.Filters.LzwFilter.Encode(content);
        var file = new HandWrittenPdf()
            .Add(1, "<< /Type /Catalog /Pages 2 0 R /OpenAction << /S /JavaScript /JS (app.alert('hi')) >> /Metadata 8 0 R >>")
            .Add(2, "<< /Type /Pages /Kids [3 0 R] /Count 1 >>")
            .Add(3, "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 612 792] /Resources << /Font << /F1 4 0 R >> >> /Contents 5 0 R /AA << /O << /S /JavaScript /JS (1) >> >> /Annots [6 0 R 7 0 R] >>")
            .Add(4, "<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica /Encoding /WinAnsiEncoding >>")
            .Add(5, "<< /Length " + lzw.Length.ToString(CultureInfo.InvariantCulture) + " /Filter /LZWDecode >>\nstream\n" + Encoding.Latin1.GetString(lzw) + "\nendstream")
            .Add(6, "<< /Type /Annot /Subtype /Square /Rect [300 300 400 400] /C [1 0 0] >>")
            .Add(7, "<< /Type /Annot /Subtype /Link /Rect [72 690 200 720] /A << /S /Launch /F (calc.exe) >> >>")
            .Add(8, HandWrittenPdf.Stream("<x:xmpmeta xmlns:x='adobe:ns:meta/'><rdf:RDF xmlns:rdf='http://www.w3.org/1999/02/22-rdf-syntax-ns#'><rdf:Description xmlns:custom='http://example.com/custom/' custom:id='42'/></rdf:RDF></x:xmpmeta>", " /Type /Metadata /Subtype /XML"));
        return file.ToArray();
    }

    [Fact]
    public void Example_ConvertToPdfA()
    {
        var file = CreateDocumentToConvert();

        #region Pdf_ConvertToPdfA
        var document = PdfDocument.Open(file);
        var result = document.ConvertToPdfA(PdfAConformance.PdfA2B);

        // When the conversion succeeds, the save writes a PDF/A-2b document; otherwise, the violations tell what it could
        // not fix, such as a font that is not embedded and has no substitute
        var pdf = result.Succeeded ? document.ToByteArray() : null;
        var reasons = string.Join(Environment.NewLine, result.Violations);
        #endregion

        Assert.NotNull(pdf);
        Assert.Empty(reasons);

        Assert.True(result.Succeeded, string.Join('\n', result.Violations));
        Assert.Equal(PdfAConformance.PdfA2B, document.PdfAConformance);
        Assert.Contains("Removed the JavaScript actions", result.Changes);
        Assert.Contains("Removed the Launch actions", result.Changes);
        Assert.Contains("Removed the additional actions (AA)", result.Changes);
        Assert.Contains("Decoded the LZWDecode streams: they are compressed with FlateDecode", result.Changes);
        Assert.Contains("Embedded a substitute of the standard font Helvetica (Liberation, with its widths)", result.Changes);
        Assert.Contains("Generated the appearance of the Square annotations that had none", result.Changes);

        var read = PdfDocument.Open(document.ToByteArray(new PdfSaveOptions { CompressStreams = false }));
        Assert.Equal("Hello, archive", read.Pages[0].ExtractText());
        var xmp = Encoding.UTF8.GetString(read.GetXmpMetadata()!);
        Assert.Contains("<pdfaid:part>2</pdfaid:part>", xmp);
        Assert.DoesNotContain("custom", xmp);
        Assert.Null(read.Catalog[PdfName.Create("OpenAction")]);
        Assert.Null(read.Pages[0].Dictionary[PdfName.Create("AA")]);
        Assert.Null(read.Pages[0].Annotations[1].Dictionary[PdfNames.A]);
        Assert.NotNull(read.Pages[0].Annotations[0].Dictionary[PdfName.Create("AP")]);
        var font = read.Pages[0].Resources!.Get<PdfDictionary>(PdfNames.Font)!.Get<PdfDictionary>(PdfName.Create("F1"))!;
        Assert.Equal("TrueType", font.GetName(PdfNames.Subtype)!.Value);
        Assert.NotNull(font.Get<PdfDictionary>(PdfName.Create("FontDescriptor"))!.Get<PdfStream>(PdfNames.FontFile2));
    }

    [Fact]
    public void ConvertToPdfA_GeneratesAppearancesWithTheOpacityOfTheAnnotations()
    {
        var file = new HandWrittenPdf()
            .Add(1, "<< /Type /Catalog /Pages 2 0 R >>")
            .Add(2, "<< /Type /Pages /Kids [3 0 R] /Count 1 /MediaBox [0 0 100 100] >>")
            .Add(3, "<< /Type /Page /Parent 2 0 R /Annots [4 0 R] >>")
            .Add(4, "<< /Type /Annot /Subtype /Square /Rect [0 0 100 100] /CA 0.5 /IC [1 0 0] >>");
        var document = PdfDocument.Open(file.ToArray());

        var result = document.ConvertToPdfA(PdfAConformance.PdfA2B);

        Assert.True(result.Succeeded, string.Join('\n', result.Violations));
        using var image = PdfDocument.Open(document.ToByteArray()).Pages[0].Render(new PdfRenderOptions { UseSystemFonts = false });
        var pixel = image.Frames[0][50, 50];
        Assert.True(pixel.R == 255 && pixel.G is >= 126 and <= 129 && pixel.B == pixel.G, $"({pixel.R}, {pixel.G}, {pixel.B})");
    }

    [Theory]
    [InlineData("/Subtype /PolyLine /Vertices [50 50 60 50 5] /LE [/None /Slash]", true)]
    [InlineData("/Subtype /PolyLine /Vertices [50 50 60 50 5] /LE [/None /Slash]", false)]
    [InlineData("/Subtype /Line /L [50 50 90 90]", true)]
    [InlineData("/Subtype /Line /L [50 50 90 90]", false)]
    public void TheGeneratedAppearanceOfALineAtTheEdgeOfItsRectangleIsNotClipped(string entries, bool flatten)
    {
        var file = new HandWrittenPdf()
            .Add(1, "<< /Type /Catalog /Pages 2 0 R >>")
            .Add(2, "<< /Type /Pages /Kids [3 0 R] /Count 1 >>")
            .Add(3, "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 200 200] /Annots [4 0 R] >>")
            .Add(4, "<< /Type /Annot /F 4 /Rect [50 50 90 90] /C [1 0 0] /BS << /W 6 >> " + entries + " >>")
            .ToArray();
        var document = PdfDocument.Open(file);
        if (flatten)
        {
            Assert.Equal(1, document.Pages[0].FlattenAnnotations());
        }
        else
        {
            var result = document.ConvertToPdfA(PdfAConformance.PdfA2B);
            Assert.True(result.Succeeded, string.Join(Environment.NewLine, result.Violations));
        }

        var options = new PdfRenderOptions { Dpi = 72, UseSystemFonts = false };
        using var before = PdfDocument.Open(file).Pages[0].Render(options);
        using var after = PdfDocument.Open(document.ToByteArray()).Pages[0].Render(options);
        for (var y = 0; y < before.Height; y++)
        {
            for (var x = 0; x < before.Width; x++)
            {
                Assert.Equal(before.Frames[0][x, y], after.Frames[0][x, y]);
            }
        }
    }

    [Fact]
    public void ConvertToPdfA_KeepsThePositionsOfTheGlyphs()
    {
        var before = PdfDocument.Open(CreateDocumentToConvert()).Pages[0].ExtractTextLayout().Lines[0].Glyphs;
        var document = PdfDocument.Open(CreateDocumentToConvert());

        document.ConvertToPdfA(PdfAConformance.PdfA3U);

        var after = PdfDocument.Open(document.ToByteArray()).Pages[0].ExtractTextLayout().Lines[0].Glyphs;
        Assert.Equal(before.Select(glyph => (glyph.Text, glyph.Origin, glyph.End)), after.Select(glyph => (glyph.Text, glyph.Origin, glyph.End)));
    }

    [Fact]
    public void ConvertToPdfA_RendersTheSubstituteFont()
    {
        var document = PdfDocument.Open(CreateDocumentToConvert());

        document.ConvertToPdfA(PdfAConformance.PdfA2B);

        // The text is drawn with the embedded font: dark pixels where the glyphs are
        using var image = Rendering.PdfRenderer.RenderPage(PdfDocument.Open(document.ToByteArray()).Pages[0], new Rendering.PdfRenderOptions { UseSystemFonts = false, Dpi = 72 });
        var dark = 0;
        for (var x = 72; x < 230; x++)
        {
            for (var y = 792 - 720; y < 792 - 695; y++)
            {
                if (image.Frames[0][x, y].R < 128)
                {
                    dark++;
                }
            }
        }

        Assert.True(dark > 200, $"{dark} dark pixels");
    }

    [Fact]
    public void ConvertToPdfA_ReadsTheSoftMasks()
    {
        // The group of the soft mask shows a text in Helvetica, and has an interpolated inline image
        const string Mask = "BT /F1 12 Tf 10 10 Td (Text) Tj ET BI /W 1 /H 1 /CS /G /BPC 8 /I true ID 0 EI";
        var document = Create(Mask);

        var errors = GetPdfAErrors(document, PdfAConformance.PdfA2B);
        Assert.Contains("The font 'Helvetica' is not embedded", errors, StringComparison.Ordinal);
        Assert.Contains("does not allow the interpolation of images", errors, StringComparison.Ordinal);
        document.PdfAConformance = PdfAConformance.None;
        var result = document.ConvertToPdfA(PdfAConformance.PdfA2B);

        Assert.True(result.Succeeded, string.Join('\n', result.Violations));
        Assert.Contains("Embedded a substitute of the standard font Helvetica (Liberation, with its widths)", result.Changes);
        Assert.Contains("Turned off the interpolation of the images", result.Changes);
        var read = PdfDocument.Open(document.ToByteArray());
        var states = read.Pages[0].Resources!.Get<PdfDictionary>(PdfNames.ExtGState)!;
        var group = states.Get<PdfDictionary>(PdfName.Create("GS"))!.Get<PdfDictionary>(PdfNames.SMask)!.Get<PdfStream>(PdfName.Create("G"))!;
        var font = group.Dictionary.Get<PdfDictionary>(PdfNames.Resources)!.Get<PdfDictionary>(PdfNames.Font)!.Get<PdfDictionary>(PdfName.Create("F1"))!;
        Assert.True(font.Get<PdfDictionary>(PdfNames.FontDescriptor)!.ContainsKey(PdfNames.FontFile2));

        // DeviceCMYK in the mask needs a CMYK output intent
        var violations = Create("0 0 0 1 k 0 0 100 100 re f").ConvertToPdfA(PdfAConformance.PdfA2B).Violations;
        Assert.Contains("The document paints with DeviceCMYK: PDF/A needs a CMYK output intent (PdfAConversionOptions.OutputIntentProfile)", violations);
        Assert.Contains(violations, violation => violation.Contains("page 1 uses DeviceCMYK", StringComparison.Ordinal));

        static PdfDocument Create(string mask) => OpenForPdfA(
            content: "/GS gs 0 0 100 100 re f",
            resources: "<< /ExtGState << /GS << /SMask << /S /Luminosity /G 5 0 R >> >> >> >>",
            objects: [HandWrittenPdf.Stream(mask, " /Type /XObject /Subtype /Form /BBox [0 0 100 100] /Group << /S /Transparency /CS /DeviceGray >> /Resources << /Font << /F1 << /Type /Font /Subtype /Type1 /BaseFont /Helvetica /Encoding /WinAnsiEncoding >> >> >>")]);
    }

    [Theory]
    [InlineData(PdfAConformance.PdfA1B)]
    [InlineData(PdfAConformance.PdfA2B)]
    [InlineData(PdfAConformance.PdfA4)]
    public void ConvertToPdfA_DoesNotShowTheHiddenAnnotations(PdfAConformance conformance)
    {
        // A hidden stamp, a link that is not shown on the screen, a hidden text field and a hidden check box, whose
        // appearances are red, and a visible stamp, which is green
        const string Widget = "<< /Type /Annot /Subtype /Widget /P 3 0 R ";
        var document = OpenForPdfA(
            pageEntries: "/Annots [5 0 R 6 0 R 7 0 R 8 0 R 9 0 R 12 0 R]",
            catalogEntries: "/AcroForm << /Fields [7 0 R 8 0 R] /DA (/Helv 12 Tf 0 g) /DR << /Font << /Helv << /Type /Font /Subtype /Type1 /BaseFont /Helvetica /Encoding /WinAnsiEncoding >> >> >> >>",
            objects:
            [
                "<< /Type /Annot /Subtype /Stamp /Rect [0 0 50 50] /F 2 /AP << /N 10 0 R >> /Popup 12 0 R >>",
                "<< /Type /Annot /Subtype /Link /Rect [0 50 50 100] /F 36 /A << /S /URI /URI (https://example.com) >> >>",
                Widget + "/FT /Tx /T (Text) /V (Value) /Rect [50 0 100 20] /F 6 /AP << /N 10 0 R >> >>",
                Widget + "/FT /Btn /T (Box) /V /Yes /AS /Yes /Rect [50 20 100 50] /F 2 /AP << /N << /Yes 10 0 R /Off 10 0 R >> >> >>",
                "<< /Type /Annot /Subtype /Stamp /Rect [50 50 100 100] /F 4 /AP << /N 11 0 R >> >>",
                HandWrittenPdf.Stream("1 0 0 rg 0 0 50 50 re f", " /Type /XObject /Subtype /Form /BBox [0 0 50 50]"),
                HandWrittenPdf.Stream("0 1 0 rg 0 0 50 50 re f", " /Type /XObject /Subtype /Form /BBox [0 0 50 50]"),
                "<< /Type /Annot /Subtype /Popup /Rect [0 0 50 50] /F 2 /Parent 5 0 R >>",
            ]);
        var options = new PdfRenderOptions { UseSystemFonts = false };
        using var before = document.Pages[0].Render(options);
        Assert.Contains("hidden annotations", GetPdfAErrors(document, conformance), StringComparison.Ordinal);
        document.PdfAConformance = PdfAConformance.None;

        var result = document.ConvertToPdfA(conformance);

        Assert.True(result.Succeeded, string.Join('\n', result.Violations));
        Assert.Contains("Removed the hidden Stamp annotations: PDF/A shows every annotation", result.Changes);
        Assert.Contains("Removed the hidden Link annotations: PDF/A shows every annotation", result.Changes);
        Assert.Contains("Removed the size and the appearance of the hidden form fields, which keep their values: PDF/A shows every annotation", result.Changes);

        var read = PdfDocument.Open(document.ToByteArray());
        using var after = read.Pages[0].Render(options);
        AssertSamePixels(before, after);
        Assert.Equal(["Widget", "Widget", "Stamp"], read.Pages[0].Annotations.Select(annotation => annotation.Subtype));
        Assert.All(read.Pages[0].Annotations, annotation => Assert.Equal(PdfAnnotationFlags.Print, annotation.Flags));
        Assert.All(read.Pages[0].Annotations, annotation => Assert.True(annotation.Dictionary.ContainsKey(PdfName.Create("AP")), annotation.Subtype));
        Assert.Equal("Value", read.Form.FindField("Text")!.Value);
        Assert.True(Assert.IsType<PdfCheckBoxField>(read.Form.FindField("Box")).IsChecked);

        // The page also stays the same when the fields change
        ((PdfTextField)read.Form.FindField("Text")!).Value = "Other";
        ((PdfCheckBoxField)read.Form.FindField("Box")!).IsChecked = false;
        using var changed = PdfDocument.Open(read.ToByteArray()).Pages[0].Render(options);
        AssertSamePixels(before, changed);
    }

    [Fact]
    public void PdfAClearsTheFlagsOfTheAnnotationsThatShowNothing()
    {
        // The widget of an invisible signature has no size, and a pop-up is a window of the viewer
        var document = OpenForPdfA(
            pageEntries: "/Annots [5 0 R 6 0 R]",
            catalogEntries: "/AcroForm << /Fields [5 0 R] >>",
            objects: ["<< /Type /Annot /Subtype /Widget /FT /Sig /T (Signature) /Rect [0 0 0 0] /F 2 /P 3 0 R >>", "<< /Type /Annot /Subtype /Popup /Rect [0 0 50 50] /F 32 >>"]);

        Assert.Equal("", GetPdfAErrors(document, PdfAConformance.PdfA2B));

        Assert.All(document.Pages[0].Annotations, annotation => Assert.Equal(PdfAnnotationFlags.Print, annotation.Flags));
    }

    [Fact]
    public void ConvertToPdfA_ReportsWhatItCannotFix()
    {
        // A font that is not a standard font, not embedded, and a CMYK fill without a CMYK output intent
        var file = new HandWrittenPdf()
            .Add(1, "<< /Type /Catalog /Pages 2 0 R >>")
            .Add(2, "<< /Type /Pages /Kids [3 0 R] /Count 1 >>")
            .Add(3, "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 612 792] /Resources << /Font << /F1 4 0 R >> >> /Contents 5 0 R >>")
            .Add(4, "<< /Type /Font /Subtype /TrueType /BaseFont /Garamond /Encoding /WinAnsiEncoding >>")
            .Add(5, HandWrittenPdf.Stream("BT /F1 12 Tf 72 700 Td (Text) Tj ET 0 0 0 1 k 0 0 10 10 re f"));
        var document = PdfDocument.Open(file.ToArray());

        var result = document.ConvertToPdfA(PdfAConformance.PdfA2B);

        Assert.False(result.Succeeded);
        Assert.Equal(PdfAConformance.None, document.PdfAConformance);
        Assert.Contains(result.Violations, violation => violation.Contains("Garamond", StringComparison.Ordinal));
        Assert.Contains("The document paints with DeviceCMYK: PDF/A needs a CMYK output intent (PdfAConversionOptions.OutputIntentProfile)", result.Violations);
    }

    [Fact]
    public void ConvertToPdfA_AddsDefaultRgbWithACmykOutputIntent()
    {
        // The CMYK profile of Imaging is an input profile: PDF/A needs an output profile
        var cmyk = Meziantou.Framework.Imaging.Metadata.IccProfile.Cgats001CompatibleCmyk.Data.ToArray();
        "prtr"u8.CopyTo(cmyk.AsSpan(12));
        var file = new HandWrittenPdf()
            .Add(1, "<< /Type /Catalog /Pages 2 0 R >>")
            .Add(2, "<< /Type /Pages /Kids [3 0 R] /Count 1 >>")
            .Add(3, "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 612 792] /Resources << >> /Contents 4 0 R >>")
            .Add(4, HandWrittenPdf.Stream("0 0 0 1 k 0 0 10 10 re f 1 0 0 rg 20 20 10 10 re f"));
        var document = PdfDocument.Open(file.ToArray());

        var result = document.ConvertToPdfA(PdfAConformance.PdfA2B, new PdfAConversionOptions { OutputIntentProfile = cmyk });

        Assert.True(result.Succeeded, string.Join('\n', result.Violations));
        Assert.Contains("Added an sRGB DefaultRGB color space: the output intent is not RGB", result.Changes);
        Assert.NotNull(document.Pages[0].Resources!.Get<PdfDictionary>(PdfNames.ColorSpace)![PdfName.Create("DefaultRGB")]);
    }

    [Fact]
    public void ConvertToPdfA_RemovesTheEncryptionAndTheFilesThatAreNotPdfA()
    {
        var source = new PdfDocument();
        source.Pages.Add(PdfSize.A4);
        source.EmbeddedFiles.Add("data.csv", "a,b"u8);
        source.Encryption = new PdfEncryption("user", "owner");
        var document = PdfDocument.Open(source.ToByteArray(), new PdfReadOptions { Password = "user" });

        var pdfA2 = document.ConvertToPdfA(PdfAConformance.PdfA2B);

        Assert.True(pdfA2.Succeeded, string.Join('\n', pdfA2.Violations));
        Assert.Contains("Removed the encryption", pdfA2.Changes);
        Assert.Contains("Removed the embedded file 'data.csv': PDF/A-2 embeds PDF/A documents only (use PDF/A-3)", pdfA2.Changes);
        Assert.Empty(PdfDocument.Open(document.ToByteArray()).EmbeddedFiles);

        var pdfA3 = PdfDocument.Open(source.ToByteArray(), new PdfReadOptions { Password = "user" });
        var result = pdfA3.ConvertToPdfA(PdfAConformance.PdfA3B);
        Assert.True(result.Succeeded, string.Join('\n', result.Violations));
        Assert.Single(PdfDocument.Open(pdfA3.ToByteArray()).EmbeddedFiles);
    }

    [Theory]
    [InlineData("header-only")]
    [InlineData("truncated")]
    [InlineData("tag-outside")]
    [InlineData("no-signature")]
    [InlineData("matrix-without-table")]
    public void ConvertToPdfA_RejectsAnInvalidOutputProfile(string kind)
    {
        var profile = Imaging.Metadata.IccProfile.Srgb.Data.ToArray();
        switch (kind)
        {
            case "header-only":
                profile = new byte[20];
                profile[8] = 2;
                "prtrRGB "u8.CopyTo(profile.AsSpan(12));
                break;
            case "truncated":
                profile = profile[..^4];
                break;
            case "tag-outside":
                profile[136] = 0x7F;
                break;
            case "no-signature":
                profile.AsSpan(36, 4).Clear();
                break;
            case "matrix-without-table":
                // A CMYK profile needs a lookup table
                "CMYK"u8.CopyTo(profile.AsSpan(16));
                break;
        }

        var document = new PdfDocument();
        document.Pages.Add(PdfSize.A4);

        var result = document.ConvertToPdfA(PdfAConformance.PdfA2B, new PdfAConversionOptions { OutputIntentProfile = profile });

        Assert.False(result.Succeeded);
        Assert.Contains(result.Violations, violation => violation.StartsWith("The profile of the options is not a valid ICC profile", StringComparison.Ordinal));
        Assert.False(document.Catalog.ContainsKey(PdfName.Create("OutputIntents")));

        // The profile of an output intent of the document is checked too
        var stream = new PdfStream(new PdfDictionary());
        stream.SetData(profile);
        document.Catalog[PdfName.Create("OutputIntents")] = new PdfArray(new PdfDictionary
        {
            [PdfNames.S] = PdfName.Create("GTS_PDFA1"),
            [PdfName.Create("DestOutputProfile")] = document.Objects.Add(stream),
        });
        Assert.Contains(document.ConvertToPdfA(PdfAConformance.PdfA2B).Violations, violation => violation.StartsWith("The profile of the output intents is not a valid ICC profile", StringComparison.Ordinal));
    }

    [Fact]
    public void ConvertToPdfA_AcceptsTheProfilesOfImaging()
    {
        foreach (var profile in new[] { Imaging.Metadata.IccProfile.Srgb, Imaging.Metadata.IccProfile.SrgbGray, Imaging.Metadata.IccProfile.DisplayP3 })
        {
            var document = new PdfDocument();
            document.Pages.Add(PdfSize.A4);

            var result = document.ConvertToPdfA(PdfAConformance.PdfA2B, new PdfAConversionOptions { OutputIntentProfile = profile.Data.ToArray() });

            Assert.True(result.Succeeded, string.Join('\n', result.Violations));
            _ = document.ToByteArray();
        }
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(3)]
    public void ConvertToPdfA_RejectsAnOutputProfileOfAnUnknownVersion(byte version)
    {
        // A renderer does not read a profile of another version, so its tags are not validated (an empty tag table is accepted)
        var profile = Imaging.Metadata.IccProfile.Srgb.Data.ToArray();
        profile[8] = version;
        var document = new PdfDocument();
        document.Pages.Add(PdfSize.A4);

        var result = document.ConvertToPdfA(PdfAConformance.PdfA2B, new PdfAConversionOptions { OutputIntentProfile = profile });

        Assert.False(result.Succeeded);
        Assert.Contains($"PDF/A-2 needs an output profile of version 2 or 4: the profile of the output intents is of version {version}", result.Violations);
        Assert.Equal(PdfAConformance.None, document.PdfAConformance);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ConvertToPdfA_RemovesTheAssociatedFilesThatAreNotPdfA(bool isInTheNameTree)
    {
        var archived = new PdfDocument { PdfAConformance = PdfAConformance.PdfA2B };
        archived.Information.Title = "Archived";
        archived.Pages.Add(PdfSize.A4);
        var source = new PdfDocument();
        var page = source.Pages.Add(PdfSize.A4);
        var text = source.EmbeddedFiles.Add("a.txt", "text"u8);
        var pdf = source.EmbeddedFiles.Add("a.pdf", archived.ToByteArray());
        var form = source.CreateForm(new PdfRectangle(0, 0, 10, 10));
        page.CreateContentBuilder().DrawForm(form);
        var formDictionary = Assert.IsType<PdfStream>(page.Resources!.Get<PdfDictionary>(PdfNames.XObject)!.Select(entry => PdfReference.ResolveIfReference(entry.Value)).Single()).Dictionary;
        var af = PdfName.Create("AF");
        page.Dictionary[af] = new PdfArray(text.Reference!, pdf.Reference!);
        formDictionary[af] = source.Objects.Add(new PdfArray(text.Reference!));
        page.Resources[PdfName.Create("Properties")] = new PdfDictionary { [PdfName.Create("P1")] = new PdfDictionary { [PdfName.Create("MCAF")] = new PdfArray(text.Reference!) } };
        if (!isInTheNameTree)
        {
            source.EmbeddedFiles.Remove(text);
        }

        var file = source.ToByteArray();
        var document = PdfDocument.Open(file);

        // The save reports the files only an association refers to
        document.PdfAConformance = PdfAConformance.PdfA2B;
        Assert.Contains("The embedded file 'a.txt' is not a PDF/A", Assert.Throws<InvalidOperationException>(() => document.ToByteArray()).Message, StringComparison.Ordinal);

        var result = document.ConvertToPdfA(PdfAConformance.PdfA2B);

        Assert.True(result.Succeeded, string.Join('\n', result.Violations));
        Assert.Single(result.Changes, change => change.Contains("'a.txt'", StringComparison.Ordinal));
        var read = PdfDocument.Open(document.ToByteArray());
        Assert.Equal(["a.pdf"], read.EmbeddedFiles.Select(embedded => embedded.FileName));
        Assert.Single(read.Pages[0].Dictionary.Get<PdfArray>(af)!);
        var readResources = read.Pages[0].Resources!;
        Assert.False(Assert.IsType<PdfStream>(PdfReference.ResolveIfReference(readResources.Get<PdfDictionary>(PdfNames.XObject)!.Single().Value)).Dictionary.ContainsKey(af));
        Assert.DoesNotContain("MCAF", readResources.Get<PdfDictionary>(PdfName.Create("Properties"))!.Get<PdfDictionary>(PdfName.Create("P1"))!.Keys.Select(key => key.Value));
        foreach (var reference in read.Objects.GetReferences())
        {
            Assert.False(reference.Resolve() is PdfDictionary dictionary && dictionary.GetText(PdfNames.F) == "a.txt");
        }

        // PDF/A-3 keeps the file associated with the page
        var pdfA3 = PdfDocument.Open(file);
        result = pdfA3.ConvertToPdfA(PdfAConformance.PdfA3B);
        Assert.True(result.Succeeded, string.Join('\n', result.Violations));
        read = PdfDocument.Open(pdfA3.ToByteArray());
        Assert.HasCount(2, read.Pages[0].Dictionary.Get<PdfArray>(af)!);
        Assert.HasCount(isInTheNameTree ? 2 : 1, read.Catalog.Get<PdfArray>(af)!);
    }

    [Theory]
    [InlineData(PdfAConformance.PdfA1B)]
    [InlineData(PdfAConformance.PdfA2U)]
    [InlineData(PdfAConformance.PdfA4)]
    public void ConvertToPdfA_ReadsTheFontsThatAreNotWrittenYet(PdfAConformance conformance)
    {
        var font = PdfFont.Load(TestHarness.RepositoryPaths.Fonts / "noto-sans/NotoSans-Regular.subset.ttf");
        var document = new PdfDocument();
        var page = document.Pages.Add(PdfSize.A4);
        page.CreateContentBuilder().DrawText("Office", font, 12, 72, 700).Complete();
        page.CreateContentBuilder().DrawInvisibleText([new("scanned", 0, 0, 50)], 14, PdfMatrix.CreateTranslation(72, 460)).Complete();

        var result = document.ConvertToPdfA(conformance);
        Assert.Empty(result.Violations);

        // The glyphs shown after the conversion are written by the save
        page.CreateContentBuilder().DrawText("AVATAR", font, 12, 72, 400).Complete();
        var text = PdfDocument.Open(document.ToByteArray()).Pages[0].ExtractText();
        Assert.Contains("Office", text, StringComparison.Ordinal);
        Assert.Contains("scanned", text, StringComparison.Ordinal);
        Assert.Contains("AVATAR", text, StringComparison.Ordinal);
    }

    [Fact]
    public void ConvertToPdfA_EmbedsTheFontsThePagesInherit()
    {
        // The font is in the resources of the page tree
        var file = new HandWrittenPdf()
            .Add(1, "<< /Type /Catalog /Pages 2 0 R >>")
            .Add(2, "<< /Type /Pages /Kids [3 0 R] /Count 1 /Resources << /Font << /F1 4 0 R >> >> >>")
            .Add(3, "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 612 792] /Contents 5 0 R >>")
            .Add(4, "<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica /Encoding /WinAnsiEncoding >>")
            .Add(5, HandWrittenPdf.Stream("BT /F1 12 Tf 72 700 Td (Inherited) Tj ET"));
        var document = PdfDocument.Open(file.ToArray());

        var result = document.ConvertToPdfA(PdfAConformance.PdfA2B);

        Assert.True(result.Succeeded, string.Join('\n', result.Violations));
        Assert.Contains("Embedded a substitute of the standard font Helvetica (Liberation, with its widths)", result.Changes);
        Assert.Equal("Inherited", PdfDocument.Open(document.ToByteArray()).Pages[0].ExtractText());
    }

    [Fact]
    public void ConvertToPdfA_FixesTheInlineImages()
    {
        // A gray inline image of 2 x 1 samples, encoded with LZWDecode and interpolated
        var lzw = Meziantou.Framework.Pdf.Filters.LzwFilter.Encode([0x20, 0xE0]);
        var content = "q 10 0 0 10 0 0 cm BI /W 2 /H 1 /BPC 8 /CS /G /I true /F /LZW /L " + lzw.Length.ToString(CultureInfo.InvariantCulture) + " ID " + Encoding.Latin1.GetString(lzw) + " EI Q";
        var file = new HandWrittenPdf()
            .Add(1, "<< /Type /Catalog /Pages 2 0 R >>")
            .Add(2, "<< /Type /Pages /Kids [3 0 R] /Count 1 >>")
            .Add(3, "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 612 792] /Contents 4 0 R >>")
            .Add(4, HandWrittenPdf.Stream(content));
        var document = PdfDocument.Open(file.ToArray());

        var result = document.ConvertToPdfA(PdfAConformance.PdfA2B);

        Assert.True(result.Succeeded, string.Join('\n', result.Violations));
        Assert.Contains("Decoded the LZWDecode inline images", result.Changes);
        var page = PdfDocument.Open(document.ToByteArray()).Pages[0];
        Assert.DoesNotContain("/LZW", Encoding.Latin1.GetString(page.GetContentData()));
        var image = Assert.Single(page.GetImages());
        Assert.Equal(PdfBoolean.False, image.Dictionary[PdfNames.Interpolate]);
        using var decoded = image.Decode()!;
        Assert.Equal(0x20, decoded.Frames[0][0, 0].R);
        Assert.Equal(0xE0, decoded.Frames[0][1, 0].R);
    }

    [Fact]
    public void ConvertToPdfA_KeepsTheOperandsSplitBetweenTheContentStreamsOfAPage()
    {
        // The rectangle has its first operands in the first stream and the others in the second one, after an inline image to fix
        var lzw = Meziantou.Framework.Pdf.Filters.LzwFilter.Encode([0x80]);
        var first = "q BI /W 1 /H 1 /BPC 8 /CS /G /F /LZW /L " + lzw.Length.ToString(CultureInfo.InvariantCulture) + " ID " + Encoding.Latin1.GetString(lzw) + " EI Q 1 0 0 rg 0 0";
        var file = new HandWrittenPdf()
            .Add(1, "<< /Type /Catalog /Pages 2 0 R >>")
            .Add(2, "<< /Type /Pages /Kids [3 0 R] /Count 1 >>")
            .Add(3, "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 612 792] /Contents [4 0 R 5 0 R] >>")
            .Add(4, HandWrittenPdf.Stream(first))
            .Add(5, HandWrittenPdf.Stream("10 10 re f"));
        var document = PdfDocument.Open(file.ToArray());

        var result = document.ConvertToPdfA(PdfAConformance.PdfA2B);

        Assert.True(result.Succeeded, string.Join('\n', result.Violations));
        var content = Encoding.Latin1.GetString(PdfDocument.Open(document.ToByteArray()).Pages[0].GetContentData());
        Assert.Contains("0 0 10 10 re", content);
        Assert.DoesNotContain("/LZW", content);
    }

    [Fact]
    public void ConvertToPdfA_ThePagesThatShareTheirContentShareItsFix()
    {
        var lzw = Meziantou.Framework.Pdf.Filters.LzwFilter.Encode([0x80]);
        var content = "q BI /W 1 /H 1 /BPC 8 /CS /G /F /LZW /L " + lzw.Length.ToString(CultureInfo.InvariantCulture) + " ID " + Encoding.Latin1.GetString(lzw) + " EI Q";
        var file = new HandWrittenPdf()
            .Add(1, "<< /Type /Catalog /Pages 2 0 R >>")
            .Add(2, "<< /Type /Pages /Kids [3 0 R 4 0 R] /Count 2 >>")
            .Add(3, "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 612 792] /Contents 5 0 R >>")
            .Add(4, "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 612 792] /Contents 5 0 R >>")
            .Add(5, HandWrittenPdf.Stream(content));
        var document = PdfDocument.Open(file.ToArray());

        var result = document.ConvertToPdfA(PdfAConformance.PdfA2B);

        Assert.True(result.Succeeded, string.Join('\n', result.Violations));
        Assert.Equal(document.Pages[0].Dictionary[PdfNames.Contents], document.Pages[1].Dictionary[PdfNames.Contents]);
        Assert.NotEqual(5, Assert.IsType<PdfReference>(document.Pages[0].Dictionary[PdfNames.Contents]).ObjectNumber);
    }

    [Fact]
    public void ConvertToPdfA_ReportsThePagesWhoseContentCannotBeDecoded()
    {
        var file = new HandWrittenPdf()
            .Add(1, "<< /Type /Catalog /Pages 2 0 R >>")
            .Add(2, "<< /Type /Pages /Kids [3 0 R] /Count 1 >>")
            .Add(3, "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 612 792] /Contents [4 0 R 5 0 R] >>")
            .Add(4, HandWrittenPdf.Stream("not flate data", " /Filter /FlateDecode"))
            .Add(5, HandWrittenPdf.Stream("0 0 10 10 re f"));
        var document = PdfDocument.Open(file.ToArray());

        var result = document.ConvertToPdfA(PdfAConformance.PdfA2B);

        Assert.False(result.Succeeded);
        Assert.Contains("The content of page 1 cannot be decoded: its inline images cannot be checked", result.Violations);
    }

    [Theory]
    [InlineData(PdfAConformance.None)]
    [InlineData((PdfAConformance)99)]
    public void ConvertToPdfA_RejectsTheLevelsItDoesNotSupport(PdfAConformance conformance)
    {
        var document = new PdfDocument();

        Assert.Throws<ArgumentOutOfRangeException>(() => document.ConvertToPdfA(conformance));
    }

    [Fact]
    public void Example_ConvertToPdfAWithAFallback()
    {
        // A page with transparency, which PDF/A-1 does not allow
        var file = new HandWrittenPdf()
            .Add(1, "<< /Type /Catalog /Pages 2 0 R >>")
            .Add(2, "<< /Type /Pages /Kids [3 0 R] /Count 1 >>")
            .Add(3, "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 612 792] /Resources << /ExtGState << /GS0 << /ca 0.5 >> >> >> /Contents 4 0 R >>")
            .Add(4, HandWrittenPdf.Stream("/GS0 gs 0 0 100 100 re f"))
            .ToArray();

        #region Pdf_ConvertToPdfA1
        var document = PdfDocument.Open(file);
        var result = document.ConvertToPdfA(PdfAConformance.PdfA1B);
        if (!result.Succeeded)
        {
            // PDF/A-1 has no transparency, no layers and no embedded files. The conversion changed the document: open
            // the file again to convert it to another level
            document = PdfDocument.Open(file);
            result = document.ConvertToPdfA(PdfAConformance.PdfA2B);
        }
        #endregion

        Assert.True(result.Succeeded, string.Join('\n', result.Violations));
        Assert.Equal(PdfAConformance.PdfA2B, document.PdfAConformance);
    }

    [Fact]
    public void ConvertToPdfA_ConvertsToPdfA1()
    {
        var document = PdfDocument.Open(CreateDocumentToConvert());

        var result = document.ConvertToPdfA(PdfAConformance.PdfA1B);

        Assert.True(result.Succeeded, string.Join('\n', result.Violations));
        Assert.Equal(PdfAConformance.PdfA1B, document.PdfAConformance);
        Assert.Contains("Set the version of the document to PDF 1.4", result.Changes);
        Assert.Contains("Removed the JavaScript actions", result.Changes);
        Assert.Contains("Decoded the LZWDecode streams: they are compressed with FlateDecode", result.Changes);
        var pdf = document.ToByteArray();
        Assert.StartsWith("%PDF-1.4", Encoding.Latin1.GetString(pdf, 0, 8), StringComparison.Ordinal);
        var read = PdfDocument.Open(pdf);
        Assert.Equal("Hello, archive", read.Pages[0].ExtractText());
        var xmp = Encoding.UTF8.GetString(read.GetXmpMetadata()!);
        Assert.Contains("<pdfaid:part>1</pdfaid:part>", xmp, StringComparison.Ordinal);
        Assert.Contains("<pdfaid:conformance>B</pdfaid:conformance>", xmp, StringComparison.Ordinal);
        Assert.Null(read.Catalog[PdfName.Create("OpenAction")]);

        // PDF/A-1 does not need the appearances of the annotations: none is generated
        Assert.Null(read.Pages[0].Annotations[0].Dictionary[PdfName.Create("AP")]);
    }

    [Fact]
    public void ConvertToPdfA_PdfA1RemovesTheTransparencyThatChangesNothing()
    {
        var document = OpenForPdfA("q /GS0 gs 10 0 0 10 0 0 cm /Im0 Do Q", pageEntries: "/Group << /S /Transparency /CS /DeviceRGB >>");
        var profile = new PdfStream(new PdfDictionary { [PdfNames.N] = PdfInteger.Get(3) });
        profile.SetData(Imaging.Metadata.IccProfile.Srgb.Data.Span);
        var mask = new PdfStream(new PdfDictionary
        {
            [PdfNames.Type] = PdfNames.XObject,
            [PdfNames.Subtype] = PdfName.Create("Image"),
            [PdfNames.Width] = PdfInteger.Get(3),
            [PdfNames.Height] = PdfInteger.Get(2),
            [PdfNames.ColorSpace] = PdfName.Create("DeviceGray"),
            [PdfNames.BitsPerComponent] = PdfInteger.Get(1),
        });

        // Two rows of 3 bits: the padding bits are not samples
        mask.SetData([0b1110_0000, 0b1110_1010]);
        var image = new PdfStream(new PdfDictionary
        {
            [PdfNames.Type] = PdfNames.XObject,
            [PdfNames.Subtype] = PdfName.Create("Image"),
            [PdfNames.Width] = PdfInteger.Get(3),
            [PdfNames.Height] = PdfInteger.Get(2),
            [PdfNames.ColorSpace] = new PdfArray(PdfName.Create("ICCBased"), document.Objects.Add(profile)),
            [PdfNames.BitsPerComponent] = PdfInteger.Get(16),
            [PdfNames.SMask] = document.Objects.Add(mask),
        });
        image.SetData([.. Enumerable.Range(0, 36).Select(i => (byte)(i * 7))]);
        var resources = document.Pages[0].Resources!;
        resources[PdfNames.XObject] = new PdfDictionary { [PdfName.Create("Im0")] = document.Objects.Add(image) };
        resources[PdfNames.ExtGState] = new PdfDictionary
        {
            [PdfName.Create("GS0")] = new PdfDictionary
            {
                [PdfName.Create("ca")] = PdfInteger.Get(1),
                [PdfName.Create("CA")] = PdfInteger.Get(1),
                [PdfName.Create("BM")] = new PdfArray(PdfName.Create("Normal"), PdfName.Create("Multiply")),
                [PdfNames.SMask] = PdfName.Create("None"),
            },
        };

        var result = document.ConvertToPdfA(PdfAConformance.PdfA1B);

        Assert.True(result.Succeeded, string.Join('\n', result.Violations));
        Assert.Contains("Replaced the sRGB profiles of version 4 with the sRGB profile of version 2", result.Changes);
        Assert.Contains("Removed the soft masks of the images that are opaque everywhere", result.Changes);
        Assert.Contains("Reduced the images of 16 bits per component to 8 bits", result.Changes);
        Assert.Contains("Replaced the lists of blend modes that start with Normal with Normal", result.Changes);
        Assert.Contains("Removed the transparency groups of the pages and the forms: nothing in the document is transparent", result.Changes);
        var read = PdfDocument.Open(document.ToByteArray());
        Assert.Null(read.Pages[0].Dictionary[PdfNames.Group]);
        var readImage = Assert.IsType<PdfStream>(PdfReference.ResolveIfReference(read.Pages[0].Resources!.Get<PdfDictionary>(PdfNames.XObject)![PdfName.Create("Im0")]!));
        Assert.Equal(8, readImage.Dictionary.GetInteger(PdfNames.BitsPerComponent));
        Assert.False(readImage.Dictionary.ContainsKey(PdfNames.SMask));
        Assert.Equal(Enumerable.Range(0, 18).Select(i => (byte)(i * 14)), readImage.GetDecodedData());
        var readProfile = Assert.IsType<PdfStream>(((PdfArray)readImage.Dictionary.GetResolved(PdfNames.ColorSpace)!).GetResolved(1));
        Assert.Equal(2, readProfile.GetDecodedData()[8]);
        var state = read.Pages[0].Resources!.Get<PdfDictionary>(PdfNames.ExtGState)!.Get<PdfDictionary>(PdfName.Create("GS0"))!;
        Assert.Equal(PdfName.Create("Normal"), state[PdfName.Create("BM")]);
    }

    [Fact]
    public void ConvertToPdfA_PdfA1ReportsTheTransparencyThatShows()
    {
        var document = OpenForPdfA("q /GS0 gs 0 0 10 10 re f Q", "<< /ExtGState << /GS0 << /ca 0.5 /BM /Multiply >> >> >>", pageEntries: "/Group << /S /Transparency >>");

        var result = document.ConvertToPdfA(PdfAConformance.PdfA1B);

        Assert.False(result.Succeeded);
        Assert.Equal(PdfAConformance.None, document.PdfAConformance);
        Assert.Contains("PDF/A-1 does not allow transparency: a graphics state has a constant alpha other than 1 (ca)", result.Violations);
        Assert.Contains("PDF/A-1 does not allow transparency: a graphics state has the blend mode Multiply", result.Violations);
        Assert.Contains("PDF/A-1 does not allow transparency: a page is a transparency group", result.Violations);
        Assert.NotNull(document.Pages[0].Dictionary[PdfNames.Group]);

        // An image whose soft mask is not opaque everywhere keeps it
        var image = OpenForPdfA("q 10 0 0 10 0 0 cm /Im0 Do Q", "<< /XObject << /Im0 5 0 R >> >>", objects: [
            HandWrittenPdf.Stream("ÿ\u0080", " /Type /XObject /Subtype /Image /Width 2 /Height 1 /ColorSpace /DeviceGray /BitsPerComponent 8 /SMask 6 0 R"),
            HandWrittenPdf.Stream("ÿþ", " /Type /XObject /Subtype /Image /Width 2 /Height 1 /ColorSpace /DeviceGray /BitsPerComponent 8")]);
        Assert.Contains("PDF/A-1 does not allow transparency: an image has a soft mask (SMask), such as an alpha channel", image.ConvertToPdfA(PdfAConformance.PdfA1B).Violations);
    }

    [Theory]
    [InlineData("", "", true)]
    [InlineData("/OFF [5 0 R]", "", false)]
    [InlineData("/BaseState /OFF", "", false)]
    [InlineData("/BaseState /OFF /ON [5 0 R]", "", true)]
    [InlineData("", "/P /AllOff", false)]
    public void ConvertToPdfA_PdfA1RemovesTheOptionalContentWhenEveryGroupIsVisible(string configuration, string policy, bool removed)
    {
        var document = OpenForPdfA(
            "/OC /L0 BDC 0 0 10 10 re f EMC /Fm Do",
            "<< /Properties << /L0 5 0 R >> /XObject << /Fm 6 0 R >> >>",
            catalogEntries: "/OCProperties << /OCGs [5 0 R] /D << " + configuration + " >> >>",
            objects: ["<< /Type /OCG /Name (Layer) >>", HandWrittenPdf.Stream("", " /Type /XObject /Subtype /Form /BBox [0 0 1 1] /OC 7 0 R"), "<< /Type /OCMD /OCGs [5 0 R] " + policy + " >>"]);

        var result = document.ConvertToPdfA(PdfAConformance.PdfA1B);

        Assert.Equal(removed, result.Succeeded);
        if (removed)
        {
            Assert.Contains("Removed the optional content (OCProperties and the OC entries): every group was visible, as PDF/A-1 shows them", result.Changes);
            var read = PdfDocument.Open(document.ToByteArray());
            Assert.False(read.Catalog.ContainsKey(PdfName.Create("OCProperties")));
            var form = Assert.IsType<PdfStream>(PdfReference.ResolveIfReference(read.Pages[0].Resources!.Get<PdfDictionary>(PdfNames.XObject)![PdfName.Create("Fm")]!));
            Assert.False(form.Dictionary.ContainsKey(PdfName.Create("OC")));
        }
        else
        {
            Assert.Contains(result.Violations, violation => violation.StartsWith("PDF/A-1 does not allow optional content, and ", StringComparison.Ordinal));
            Assert.True(document.Catalog.ContainsKey(PdfName.Create("OCProperties")));
        }
    }

    [Fact]
    public void ConvertToPdfA_PdfA1RemovesTheEmbeddedFiles()
    {
        var source = new PdfDocument();
        var page = source.Pages.Add(PdfSize.A4);
        var file = source.EmbeddedFiles.Add("data.csv", "a,b"u8);
        page.Annotations.AddFileAttachment(PdfRectangle.FromSize(10, 10, 16, 20), file);
        var document = PdfDocument.Open(source.ToByteArray());

        var result = document.ConvertToPdfA(PdfAConformance.PdfA1B);

        Assert.True(result.Succeeded, string.Join('\n', result.Violations));
        Assert.Contains("Removed the FileAttachment annotations", result.Changes);
        Assert.Contains("Removed the embedded file 'data.csv': PDF/A-1 does not allow embedded files", result.Changes);
        var pdf = document.ToByteArray();
        var read = PdfDocument.Open(pdf);
        Assert.Empty(read.EmbeddedFiles);
        Assert.Empty(read.Pages[0].Annotations);
        Assert.DoesNotContain("/EmbeddedFiles", Encoding.Latin1.GetString(pdf), StringComparison.Ordinal);
    }

    [Fact]
    public void ConvertToPdfA_PdfA1ReportsTheFontSubsetsWithoutCidSet()
    {
        var document = OpenForPdfA("", "<< /Font << /F1 5 0 R >> >>", objects: [
            "<< /Type /Font /Subtype /Type0 /BaseFont /ABCDEF+Noto /Encoding /Identity-H /DescendantFonts [6 0 R] >>",
            "<< /Type /Font /Subtype /CIDFontType2 /BaseFont /ABCDEF+Noto /CIDSystemInfo << /Registry (Adobe) /Ordering (Identity) /Supplement 0 >> /FontDescriptor 7 0 R /CIDToGIDMap /Identity >>",
            "<< /Type /FontDescriptor /FontName /ABCDEF+Noto /Flags 4 /FontBBox [0 0 1000 1000] /ItalicAngle 0 /Ascent 800 /Descent -200 /CapHeight 700 /StemV 80 /FontFile2 8 0 R >>",
            HandWrittenPdf.Stream("")]);

        var result = document.ConvertToPdfA(PdfAConformance.PdfA1B);

        Assert.Contains("PDF/A-1 needs the CIDSet of the font subset 'ABCDEF+Noto' (ISO 19005-1, 6.3.5): the library does not write it for the fonts of the file", result.Violations);
    }

    [Theory]
    [InlineData(PdfAConformance.PdfA4, null)]
    [InlineData(PdfAConformance.PdfA4E, "E")]
    [InlineData(PdfAConformance.PdfA4F, "F")]
    public void ConvertToPdfA_ConvertsToPdfA4(PdfAConformance conformance, string? level)
    {
        var document = PdfDocument.Open(CreateDocumentToConvert());
        if (conformance == PdfAConformance.PdfA4F)
        {
            document.EmbeddedFiles.Add("data.csv", "a,b"u8);
        }

        var result = document.ConvertToPdfA(conformance);

        Assert.True(result.Succeeded, string.Join('\n', result.Violations));
        Assert.Equal(conformance, document.PdfAConformance);
        Assert.Contains("Set the version of the document to PDF 2.0", result.Changes);
        Assert.Contains("Removed the Launch actions", result.Changes);
        Assert.Contains("Removed the additional actions PDF/A-4 does not allow (AA)", result.Changes);
        Assert.DoesNotContain("Removed the JavaScript actions", result.Changes);
        var read = PdfDocument.Open(document.ToByteArray());
        Assert.Equal(PdfVersion.Pdf20, read.Version);
        Assert.Null(read.Trailer[PdfNames.Info]);
        var xmp = Encoding.UTF8.GetString(read.GetXmpMetadata()!);
        Assert.Contains("<pdfaid:part>4</pdfaid:part>", xmp, StringComparison.Ordinal);
        Assert.Contains("<pdfaid:rev>2020</pdfaid:rev>", xmp, StringComparison.Ordinal);
        Assert.Equal(level is not null, xmp.Contains("pdfaid:conformance", StringComparison.Ordinal));
        if (level is not null)
        {
            Assert.Contains("<pdfaid:conformance>" + level + "</pdfaid:conformance>", xmp, StringComparison.Ordinal);
        }

        // PDF/A-4 allows the JavaScript actions
        Assert.NotNull(read.Catalog[PdfName.Create("OpenAction")]);
        Assert.Null(read.Pages[0].Dictionary[PdfName.Create("AA")]);
        Assert.NotNull(read.Pages[0].Annotations[0].Dictionary[PdfName.Create("AP")]);
        Assert.Equal(conformance == PdfAConformance.PdfA4F ? 1 : 0, read.EmbeddedFiles.Count);
    }

    [Fact]
    public void ConvertToPdfA_PdfA4KeepsTheActionsItAllows()
    {
        var document = OpenForPdfA(
            catalogEntries: "/Version /1.7 /AA << /WC << /S /JavaScript /JS (1) >> >> /Requirements [<< /Type /Requirement /S /EnableJavaScripts >>]",
            pageEntries: "/Annots [5 0 R] /PresSteps << >>",
            objects: "<< /Type /Annot /Subtype /Link /Rect [0 0 10 10] /F 4 /AA << /E << /S /JavaScript /JS (1) >> /PO << /S /JavaScript /JS (2) >> /X << /S /Launch /F (a.exe) >> >> >>");

        var result = document.ConvertToPdfA(PdfAConformance.PdfA4);

        Assert.True(result.Succeeded, string.Join('\n', result.Violations));
        Assert.Contains("Removed the version of the catalog: the document is a PDF 2.0 document", result.Changes);
        Assert.Contains("Removed the additional actions PDF/A-4 does not allow (AA)", result.Changes);
        Assert.Contains("Removed the presentation steps of the pages (PresSteps)", result.Changes);
        Assert.Contains("Removed the requirements of the document (Requirements)", result.Changes);
        var read = PdfDocument.Open(document.ToByteArray());
        Assert.True(read.Catalog[PdfNames.Version] is null or PdfName { Value: "2.0" });
        Assert.Null(read.Catalog[PdfName.Create("AA")]);
        Assert.Null(read.Catalog[PdfName.Create("Requirements")]);
        Assert.Equal(["E"], read.Pages[0].Annotations[0].Dictionary.Get<PdfDictionary>(PdfName.Create("AA"))!.Keys.Select(key => key.Value));
    }

    [Theory]
    [InlineData("/S /URI /URI (https://example.com)", true)]
    [InlineData("/S /Launch /F (a.exe)", false)]
    [InlineData("/S /URI /URI (https://example.com) /Next 6 0 R", false)]
    public void ConvertToPdfA_FollowsTheChainedActionsOnce(string lastAction, bool isKept)
    {
        // 40 levels of actions, each with 10 references to the following one: 10^40 paths
        const int Levels = 40;
        var annotation = "<< /Type /Annot /Subtype /Link /Rect [0 0 10 10] /F 4 /A 6 0 R >>";
        var actions = Enumerable.Range(0, Levels).Select(i => string.Create(CultureInfo.InvariantCulture, $"<< /S /URI /URI (https://example.com) /Next [{string.Join(' ', Enumerable.Repeat(string.Create(CultureInfo.InvariantCulture, $"{i + 7} 0 R"), 10))}] >>"));
        var document = OpenForPdfA(catalogEntries: "", pageEntries: "/Annots [5 0 R 5 0 R]", objects: [annotation, .. actions, "<< " + lastAction + " >>"]);

        var result = document.ConvertToPdfA(PdfAConformance.PdfA2B);

        Assert.True(result.Succeeded, string.Join('\n', result.Violations));
        Assert.Equal(isKept, document.Pages[0].Annotations[0].Dictionary.ContainsKey(PdfNames.A));
        Assert.Equal(isKept, !result.Changes.Any(change => change is "Removed the Launch actions" or "Removed the unknown actions"));
    }

    [Theory]
    [InlineData(PdfAConformance.PdfA1B, "/2.7", "1.4")]
    [InlineData(PdfAConformance.PdfA2B, "/2.7", "1.7")]
    [InlineData(PdfAConformance.PdfA2B, "/1.9", "1.7")]
    [InlineData(PdfAConformance.PdfA3B, "/2.0", "1.7")]
    [InlineData(PdfAConformance.PdfA4, "/2.7", "2.0")]
    [InlineData(PdfAConformance.PdfA4, "/2.0", "2.0")]
    [InlineData(PdfAConformance.PdfA4E, "/9.9", "2.0")]
    [InlineData(PdfAConformance.PdfA4, "/2.x", "2.0")]
    public void ConvertToPdfA_LowersALaterVersionOfTheCatalog(PdfAConformance conformance, string catalogVersion, string expectedVersion)
    {
        var document = OpenForPdfA(catalogEntries: "/Version " + catalogVersion);

        var result = document.ConvertToPdfA(conformance);

        Assert.True(result.Succeeded, string.Join('\n', result.Violations));
        var read = PdfDocument.Open(document.ToByteArray());
        Assert.Equal(expectedVersion, read.Version.ToString());
        Assert.True(read.Catalog[PdfNames.Version] is null or PdfName { Value: "1.4" or "1.7" or "2.0" });
    }

    [Fact]
    public void PdfA4_SavesALaterVersionOfTheCatalogAsPdf20()
    {
        var document = OpenForPdfA(catalogEntries: "/Version /2.7");
        Assert.True(document.ConvertToPdfA(PdfAConformance.PdfA4).Succeeded);
        document.Catalog[PdfNames.Version] = PdfName.Create("2.7");

        var read = PdfDocument.Open(document.ToByteArray());

        Assert.Equal(PdfVersion.Pdf20, read.Version);
        Assert.Null(read.Catalog[PdfNames.Version]);
    }

    [Theory]
    [InlineData(PdfAConformance.PdfA4, false, false)]
    [InlineData(PdfAConformance.PdfA4E, true, false)]
    [InlineData(PdfAConformance.PdfA4F, true, true)]
    public void ConvertToPdfA_PdfA4EmbedsTheFilesItAllows(PdfAConformance conformance, bool keepsTheFile, bool keepsTheAnnotation)
    {
        var source = new PdfDocument();
        var page = source.Pages.Add(PdfSize.A4);
        var file = source.EmbeddedFiles.Add("data.csv", "a,b"u8);
        page.Annotations.AddFileAttachment(PdfRectangle.FromSize(10, 10, 16, 20), file);
        var document = PdfDocument.Open(source.ToByteArray());

        var result = document.ConvertToPdfA(conformance);

        Assert.True(result.Succeeded, string.Join('\n', result.Violations));
        Assert.Equal(!keepsTheFile, result.Changes.Contains("Removed the embedded file 'data.csv': PDF/A-4 embeds PDF/A documents only (use PDF/A-4f)"));
        var read = PdfDocument.Open(document.ToByteArray());
        Assert.Equal(keepsTheFile ? 1 : 0, read.EmbeddedFiles.Count);
        Assert.Equal(keepsTheAnnotation ? 1 : 0, read.Pages[0].Annotations.Count);
        if (keepsTheFile)
        {
            var embedded = read.EmbeddedFiles.Single();
            Assert.Equal("application/octet-stream", embedded.MimeType);
            Assert.NotNull(embedded.Dictionary.GetName(PdfName.Create("AFRelationship")));
        }
    }

    [Fact]
    public void Example_ConvertToPdfA4F()
    {
        var file = CreateDocumentToConvert();

        #region Pdf_ConvertToPdfA4F
        var document = PdfDocument.Open(file);
        document.EmbeddedFiles.Add("data.csv", "Product,Price\nBook,12\n"u8, new PdfEmbeddedFileOptions
        {
            MimeType = "text/csv",
            Relationship = PdfAssociatedFileRelationship.Data,
        });

        // PDF/A-4f embeds files of any format. PDF/A-4 is based on PDF 2.0: the save writes the document information in
        // the XMP metadata only
        var result = document.ConvertToPdfA(PdfAConformance.PdfA4F);
        var pdf = result.Succeeded ? document.ToByteArray() : null;
        #endregion

        Assert.True(result.Succeeded, string.Join('\n', result.Violations));
        var read = PdfDocument.Open(pdf!);
        Assert.Equal(PdfVersion.Pdf20, read.Version);
        Assert.Equal("data.csv", read.EmbeddedFiles.Single().FileName);
    }

    [Fact]
    public void AutoTag_AFigureWhoseBoxIsNotFiniteHasNoBox()
    {
        var file = new HandWrittenPdf()
            .Add(1, "<< /Type /Catalog /Pages 2 0 R >>")
            .Add(2, "<< /Type /Pages /Kids [3 0 R] /Count 1 /MediaBox [0 0 200 800] >>")
            .Add(3, "<< /Type /Page /Parent 2 0 R /Contents 4 0 R >>")
            .Add(4, HandWrittenPdf.Stream(string.Concat(Enumerable.Repeat("50 0 0 50 72 400 cm ", 181)) + "BI /W 1 /H 1 /CS /G /BPC 8 ID a EI"))
            .ToArray();
        var document = PdfDocument.Open(file);

        var result = document.AutoTag();

        Assert.Equal(1, result.Figures);
        Assert.DoesNotContain("BBox", Encoding.Latin1.GetString(document.ToByteArray(new PdfSaveOptions { CompressStreams = false, UseObjectStreams = false })), StringComparison.Ordinal);
    }

    [Fact]
    public void AutoTagKeepsTheOperatorsAsTheyAre()
    {
        const string Content = "q 0.0000004 0 0 0.0000004 0 0 cm 0 0 m 250000000 0 l 250000000 250000000 l f Q\nBT /F1 12 Tf 72 700 Td (Text) Tj ET";
        var file = new HandWrittenPdf()
            .Add(1, "<< /Type /Catalog /Pages 2 0 R >>")
            .Add(2, "<< /Type /Pages /Kids [3 0 R] /Count 1 /MediaBox [0 0 200 800] /Resources << /Font << /F1 4 0 R >> >> >>")
            .Add(3, "<< /Type /Page /Parent 2 0 R /Contents 5 0 R >>")
            .Add(4, "<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica /Encoding /WinAnsiEncoding >>")
            .Add(5, HandWrittenPdf.Stream(Content))
            .ToArray();
        var document = PdfDocument.Open(file);
        using var before = document.Pages[0].Render(new PdfRenderOptions { UseSystemFonts = false });

        document.AutoTag();

        var content = Encoding.Latin1.GetString(document.Pages[0].GetContentData());
        Assert.Contains("0.0000004 0 0 0.0000004 0 0 cm", content, StringComparison.Ordinal);
        Assert.Contains("(Text) Tj", content, StringComparison.Ordinal);
        Assert.Contains("BDC", content, StringComparison.Ordinal);
        using var after = PdfDocument.Open(document.ToByteArray()).Pages[0].Render(new PdfRenderOptions { UseSystemFonts = false });
        for (var y = 0; y < before.Height; y++)
        {
            for (var x = 0; x < before.Width; x++)
            {
                if (before.Frames[0][x, y] != after.Frames[0][x, y])
                    Assert.Fail($"The pixel ({x}, {y}) changed");
            }
        }
    }

    [Fact]
    public void AutoTagRemovesTheMarkedContentOfALostStructure()
    {
        const string Content = "/OC /MC0 BDC /H1 << /MCID 1 >> BDC BT /F1 18 Tf 20 700 Td (Title) Tj ET EMC EMC "
            + "/P /MC1 BDC BT /F1 10 Tf 20 600 Td (Body text) Tj ET EMC "
            + "/Span << /MCID 2 /ActualText (Accents) >> BDC BT /F1 10 Tf 20 500 Td (Acc) Tj ET EMC "
            + "/Artifact << /Type /Pagination >> BDC /Span << /Lang (en) >> BDC BT /F1 10 Tf 20 400 Td (Other text) Tj ET EMC EMC EMC";
        var file = new HandWrittenPdf()
            .Add(1, "<< /Type /Catalog /Pages 2 0 R /OCProperties << /OCGs [6 0 R] /D << >> >> >>")
            .Add(2, "<< /Type /Pages /Kids [3 0 R] /Count 1 /MediaBox [0 0 200 800] /Resources << /Font << /F1 4 0 R >> /XObject << /Fm1 7 0 R >> /Properties << /MC0 6 0 R /MC1 << /MCID 0 >> >> >> >>")
            .Add(3, "<< /Type /Page /Parent 2 0 R /Contents 5 0 R /StructParents 7 /Annots [8 0 R] >>")
            .Add(4, "<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica /Encoding /WinAnsiEncoding >>")
            .Add(5, HandWrittenPdf.Stream(Content))
            .Add(6, "<< /Type /OCG /Name (Layer) >>")
            .Add(7, HandWrittenPdf.Stream("0 0 5 5 re f", " /Type /XObject /Subtype /Form /BBox [0 0 5 5] /StructParents 0"))
            .Add(8, "<< /Type /Annot /Subtype /Square /Rect [0 0 10 10] /StructParent 0 >>");
        var document = PdfDocument.Open(file.ToArray());
        var text = document.Pages[0].ExtractText();

        document.AutoTag();

        var read = PdfDocument.Open(document.ToByteArray());
        var page = read.Pages[0];
        var content = Encoding.Latin1.GetString(page.GetContentData());
        var identifiers = Regex.Matches(content, @"/MCID (?<id>\d+)", RegexOptions.None, TimeSpan.FromSeconds(1)).Select(match => int.Parse(match.Groups["id"].Value, CultureInfo.InvariantCulture)).ToList();
        Assert.Equal(Enumerable.Range(0, identifiers.Count), identifiers);
        Assert.HasCount(4, identifiers);
        Assert.Contains("/OC /MC0 BDC", content, StringComparison.Ordinal);
        Assert.Contains("(Accents)", content, StringComparison.Ordinal);
        Assert.Contains("(en)", content, StringComparison.Ordinal);
        Assert.DoesNotContain("/MC1", content, StringComparison.Ordinal);
        Assert.DoesNotContain("/Artifact", content, StringComparison.Ordinal);
        Assert.Equal(Regex.Count(content, "BDC", RegexOptions.None, TimeSpan.FromSeconds(1)) + 1, Regex.Count(content, "EMC", RegexOptions.None, TimeSpan.FromSeconds(1)));
        Assert.Equal(text, page.ExtractText());

        // The keys of the lost parent tree are gone: the page has a new one
        Assert.False(page.Annotations[0].Dictionary.ContainsKey(PdfName.Create("StructParent")));
        Assert.False(page.Resources!.Get<PdfDictionary>(PdfNames.XObject)!.Get<PdfStream>(PdfName.Create("Fm1"))!.Dictionary.ContainsKey(PdfName.Create("StructParents")));
        Assert.Equal(0, page.Dictionary.GetInteger(PdfName.Create("StructParents"), -1));
        Assert.DoesNotContain(PdfAccessibilityIssueKind.UntaggedContent, PdfAccessibilityInspector.Inspect(read).Issues.Select(issue => issue.Kind));
    }

    [Theory]
    [InlineData("/Span << /ActualText (Caf\\351 au lait) >> BDC (Cafe) Tj ( au) Tj ( lait) Tj EMC", 3)]
    [InlineData("/Span /MC0 BDC (Cafe) Tj [( au)] TJ EMC", 2)] // The property list is a resource
    [InlineData("/Span << /ActualText (Caf\\351) >> BDC (Ca) Tj /Span << /ActualText (no) >> BDC (f) Tj EMC (e) Tj EMC", 3)] // A sequence inside the other one
    [InlineData("/Span << /ActualText (Caf\\351) >> BDC (Ca) Tj (fe) Tj", 2)] // A sequence that the content does not end
    [InlineData("/Span << /ActualText (Caf\\351) >> BDC () Tj (Cafe) Tj EMC", 2)] // The first operator shows no glyph
    public void AutoTagTagsAllTheTextThatAReplacementTextReplaces(string operators, int count)
    {
        var file = new HandWrittenPdf()
            .Add(1, "<< /Type /Catalog /Pages 2 0 R >>")
            .Add(2, "<< /Type /Pages /Kids [3 0 R] /Count 1 /MediaBox [0 0 300 800] /Resources << /Font << /F1 4 0 R >> /Properties << /MC0 << /ActualText (Caf\\351 au) >> >> >> >>")
            .Add(3, "<< /Type /Page /Parent 2 0 R /Contents 5 0 R >>")
            .Add(4, "<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica /Encoding /WinAnsiEncoding >>")
            .Add(5, HandWrittenPdf.Stream("BT /F1 10 Tf 20 600 Td " + operators + " ET"));
        var document = PdfDocument.Open(file.ToArray());
        var text = document.Pages[0].ExtractText();
        Assert.StartsWith("Caf\u00E9", text, StringComparison.Ordinal);

        document.AutoTag();

        var page = PdfDocument.Open(document.ToByteArray()).Pages[0];
        var content = Encoding.Latin1.GetString(page.GetContentData());
        Assert.DoesNotContain("/Artifact", content, StringComparison.Ordinal);
        Assert.Equal(count, Regex.Count(content, @"/P <<\s*/MCID \d+\s*>>\s*BDC\s+[^\n]*T[jJ]", RegexOptions.None, TimeSpan.FromSeconds(1)));
        Assert.Equal(text, page.ExtractText());
    }

    [Fact]
    public void AutoTagAPageCopiedFromATaggedDocument()
    {
        var source = PdfDocument.Open(CreateTaggedSource());
        var target = new PdfDocument();
        target.Pages.Add(source.Pages[0]);

        target.AutoTag();

        var content = Encoding.Latin1.GetString(PdfDocument.Open(target.ToByteArray()).Pages[0].GetContentData());
        var identifiers = Regex.Matches(content, @"/MCID (?<id>\d+)", RegexOptions.None, TimeSpan.FromSeconds(1)).Select(match => match.Groups["id"].Value).ToList();
        Assert.Equal(["0", "1"], identifiers);

        static byte[] CreateTaggedSource()
        {
            var document = new PdfDocument();
            var page = document.Pages.Add(PdfSize.A4);
            page.CreateContentBuilder().DrawText("Title", PdfFont.GetStandardFont(PdfStandardFont.Helvetica), 20, 50, 700).DrawText("A paragraph of text", PdfFont.GetStandardFont(PdfStandardFont.Helvetica), 10, 50, 600);
            document.AutoTag();
            return document.ToByteArray();
        }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void ExtractLayout_ReadsThePageOnceForAllItsTables(bool labelInBox)
    {
        // A form with a box and a label on each line: a group of rules for each box
        var small = Measure(100);
        var large = Measure(400);

        // The text and the rules were read again for each box: 16 times the allocations for 4 times the boxes
        Assert.True(large < 6 * small, $"{large} bytes for 400 boxes, {small} for 100");

        long Measure(int count)
        {
            var content = string.Concat(Enumerable.Range(0, count).Select(i => string.Create(CultureInfo.InvariantCulture, $"{10 + (i % 4 * 140)} {(i / 4 * 20) + 10} 5 5 re S BT /F1 4 Tf {(labelInBox ? 10 : 20) + (i % 4 * 140)} {(i / 4 * 20) + 11} Td (Label) Tj ET\n")));
            var document = PdfDocument.Open(new HandWrittenPdf()
                .Add(1, "<< /Type /Catalog /Pages 2 0 R >>")
                .Add(2, "<< /Type /Pages /Kids [3 0 R] /Count 1 /MediaBox [0 0 600 3000] /Resources << /Font << /F1 4 0 R >> >> >>")
                .Add(3, "<< /Type /Page /Parent 2 0 R /Contents 5 0 R >>")
                .Add(4, "<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica /Encoding /WinAnsiEncoding >>")
                .Add(5, HandWrittenPdf.Stream(content))
                .ToArray());
            _ = document.Pages[0].ExtractText();
            var before = GC.GetAllocatedBytesForCurrentThread();
            var layout = document.ExtractLayout();
            var allocated = GC.GetAllocatedBytesForCurrentThread() - before;
            Assert.Equal(count, layout[0].Nodes.Count(node => node.Kind == PdfLayoutNodeKind.Table));
            return allocated;
        }
    }

    [Fact]
    public void AutoTagTagsTheImagesOfAFormAsOneFigure()
    {
        // The form 6 paints two images, the form 8 an image and a text
        var file = new HandWrittenPdf()
            .Add(1, "<< /Type /Catalog /Pages 2 0 R >>")
            .Add(2, "<< /Type /Pages /Kids [3 0 R] /Count 1 /MediaBox [0 0 600 800] /Resources << /XObject << /Fm1 6 0 R /Fm2 8 0 R /Im1 7 0 R >> >> >>")
            .Add(3, "<< /Type /Page /Parent 2 0 R /Contents 5 0 R >>")
            .Add(4, "<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica /Encoding /WinAnsiEncoding >>")
            .Add(5, HandWrittenPdf.Stream("/Fm1 Do q 1 0 0 1 0 300 cm /Fm2 Do Q q 50 0 0 50 300 100 cm /Im1 Do Q"))
            .Add(6, HandWrittenPdf.Stream("q 50 0 0 50 100 100 cm /Im1 Do Q q 60 0 0 60 100 200 cm /Im1 Do Q", " /Type /XObject /Subtype /Form /BBox [0 0 600 800] /Resources << /XObject << /Im1 7 0 R >> >>"))
            .Add(7, HandWrittenPdf.Stream("FF", " /Type /XObject /Subtype /Image /Width 1 /Height 1 /ColorSpace /DeviceGray /BitsPerComponent 8 /Filter /ASCIIHexDecode"))
            .Add(8, HandWrittenPdf.Stream("q 50 0 0 50 100 300 cm /Im1 Do Q BT /F1 12 Tf 100 280 Td (Text) Tj ET", " /Type /XObject /Subtype /Form /BBox [0 0 600 800] /Resources << /Font << /F1 4 0 R >> /XObject << /Im1 7 0 R >> >>"));
        var document = PdfDocument.Open(file.ToArray());
        Assert.Equal(4, document.ExtractLayout()[0].Nodes.Count(node => node.Kind == PdfLayoutNodeKind.Figure));

        var result = document.AutoTag(new PdfAutoTagOptions { FigureAlternateText = image => image.Bounds.Width.ToString(CultureInfo.InvariantCulture) });

        Assert.Equal(2, result.Figures);
        Assert.Equal(0, result.FiguresWithoutAlternateText);
        var read = PdfDocument.Open(document.ToByteArray());
        var elements = Assert.Single(read.StructureTree.Elements).Children;
        Assert.Equal(["Figure", "Figure", "P"], elements.Select(element => element.Type).Order(StringComparer.Ordinal));

        // Each element has content
        Assert.All(elements, element => Assert.NotNull(element.Dictionary.GetResolved(PdfName.Create("K"))));
        var figure = elements.Single(element => element.AlternateDescription?.Contains('\n', StringComparison.Ordinal) is true);
        Assert.Equal(["50", "60"], figure.AlternateDescription!.Split('\n').Order(StringComparer.Ordinal));
        Assert.Equal([100d, 100, 160, 260], ((PdfArray)figure.GetAttribute("Layout", "BBox")!).Select(item => ((PdfNumber)item).DoubleValue));
        Assert.DoesNotContain(PdfAccessibilityIssueKind.UntaggedContent, PdfAccessibilityInspector.Inspect(read).Issues.Select(issue => issue.Kind));
    }

    [Fact]
    public void AutoTagWritesNothingAfterAnInlineImageCutByTheEndOfTheContent()
    {
        // The image has no EI: its data is every byte after ID, so a marked-content operator after it would become its data
        const string Content = "BT /F1 12 Tf 72 700 Td (Text) Tj ET\nq 50 0 0 50 72 400 cm BI /W 2 /H 2 /CS /G /BPC 8 ID ";
        var file = new HandWrittenPdf()
            .Add(1, "<< /Type /Catalog /Pages 2 0 R >>")
            .Add(2, "<< /Type /Pages /Kids [3 0 R] /Count 1 /MediaBox [0 0 200 800] /Resources << /Font << /F1 4 0 R >> >> >>")
            .Add(3, "<< /Type /Page /Parent 2 0 R /Contents 5 0 R >>")
            .Add(4, "<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica /Encoding /WinAnsiEncoding >>")
            .Add(5, HandWrittenPdf.Stream(Content))
            .ToArray();
        var document = PdfDocument.Open(file);

        document.AutoTag();

        var content = Encoding.Latin1.GetString(PdfDocument.Open(document.ToByteArray()).Pages[0].GetContentData());
        Assert.Contains("BDC", content, StringComparison.Ordinal);
        Assert.EndsWith("BI /W 2 /H 2 /CS /G /BPC 8 ID ", content, StringComparison.Ordinal);
    }

    [Fact]
    public void ExtractLayout_IgnoresTheGlyphsAtAnInfinitePosition()
    {
        // The font size overflows to the largest double: the glyphs after the first one are at an infinite position
        var content = "BT /F1 20 Tf 72 720 Td (Title) Tj ET\nBT /F1 1" + new string('0', 400) + " Tf 72 690 Td (Huge text) Tj ET\nBT /F1 11 Tf 72 660 Td (Body text.) Tj ET";
        var file = new HandWrittenPdf()
            .Add(1, "<< /Type /Catalog /Pages 2 0 R >>")
            .Add(2, "<< /Type /Pages /Kids [3 0 R] /Count 1 /MediaBox [0 0 612 792] /Resources << /Font << /F1 4 0 R >> >> >>")
            .Add(3, "<< /Type /Page /Parent 2 0 R /Contents 5 0 R >>")
            .Add(4, "<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica /Encoding /WinAnsiEncoding >>")
            .Add(5, HandWrittenPdf.Stream(content))
            .ToArray();
        var document = PdfDocument.Open(file);

        var nodes = document.Pages[0].ExtractLayout().Nodes;

        Assert.All(nodes, node => Assert.True(double.IsFinite(node.Bounds.Width) && node.Bounds.Width >= 0 && double.IsFinite(node.Bounds.Height) && node.Bounds.Height >= 0, $"{node.Kind}: {node.Bounds}"));
        Assert.Equal(["Title", "Body text."], document.Pages[0].ExtractTextLayout().Lines.Select(line => line.Text));
        Assert.Contains(nodes, node => node is { Kind: PdfLayoutNodeKind.Heading, Text: "Title" });
        Assert.Contains(nodes, node => node is { Kind: PdfLayoutNodeKind.Paragraph, Text: "Body text." });
        document.AutoTag();
        Assert.True(PdfDocument.Open(document.ToByteArray()).StructureTree.Exists);
    }

    [Fact]
    public void ConvertToPdfA_LevelANeedsTheTextOfTheGlyphs()
    {
        var font = (EmbeddedPdfFont)PdfFont.Load(RepositoryPaths.Fonts / "noto-sans/NotoSans-Regular.subset.ttf");
        var document = new PdfDocument();
        document.Pages.Add(PdfSize.A4).CreateContentBuilder().BeginText().SetFont(font, 10).ShowGlyphs([new PdfGlyph(font.Face.MapCodePoint('A'), 0, 0)]).EndText();
        document = PdfDocument.Open(document.ToByteArray());
        document.AutoTag();

        var result = document.ConvertToPdfA(PdfAConformance.PdfA2A);

        Assert.False(result.Succeeded);
        Assert.Contains(result.Violations, violation => violation.Contains("no Unicode text", StringComparison.Ordinal));
    }

    [Fact]
    public void ExtractLayout_KeepsTheTextBesideATableAndTheFiguresInTheirColumn()
    {
        var content = string.Join('\n',
            "BT /F1 11 Tf 72 720 Td (Left column text.) Tj ET",
            "BT /F1 11 Tf 72 706 Td (More left text.) Tj ET",
            "BT /F1 11 Tf 350 720 Td (Right column text.) Tj ET",
            "BT /F1 11 Tf 350 706 Td (More right text.) Tj ET",
            "q 50 0 0 50 72 620 cm BI /W 2 /H 2 /CS /G /BPC 8 ID \u0000\u00ff\u0000\u00ff EI Q",
            "0.5 w 72 500 m 300 500 l S 72 520 m 300 520 l S 72 540 m 300 540 l S 72 500 m 72 540 l S 186 500 m 186 540 l S 300 500 m 300 540 l S",
            "BT /F1 11 Tf 80 526 Td (Name) Tj ET BT /F1 11 Tf 194 526 Td (Value) Tj ET",
            "BT /F1 11 Tf 80 506 Td (A) Tj ET BT /F1 11 Tf 194 506 Td (1) Tj ET",
            "BT /F1 11 Tf 304 526 Td (Note) Tj ET");
        var file = new HandWrittenPdf()
            .Add(1, "<< /Type /Catalog /Pages 2 0 R >>")
            .Add(2, "<< /Type /Pages /Kids [3 0 R] /Count 1 /MediaBox [0 0 612 792] /Resources << /Font << /F1 4 0 R >> >> >>")
            .Add(3, "<< /Type /Page /Parent 2 0 R /Contents 5 0 R >>")
            .Add(4, "<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica /Encoding /WinAnsiEncoding >>")
            .Add(5, HandWrittenPdf.Stream(content))
            .ToArray();

        var nodes = PdfDocument.Open(file).Pages[0].ExtractLayout().Nodes;

        var left = nodes.ToList().FindIndex(node => node.Text.StartsWith("Left", StringComparison.Ordinal));
        var right = nodes.ToList().FindIndex(node => node.Text.StartsWith("Right", StringComparison.Ordinal));
        var figure = nodes.ToList().FindIndex(node => node.Kind == PdfLayoutNodeKind.Figure);
        Assert.True(left < figure && figure < right, string.Join(" | ", nodes.Select(node => node.Kind + ":" + node.Text)));
        var table = Assert.Single(nodes, node => node.Kind == PdfLayoutNodeKind.Table);
        Assert.Equal(["Name", "Value", "A", "1"], table.Children.Select(cell => cell.Text));
        Assert.Contains(nodes, node => node.Kind == PdfLayoutNodeKind.Paragraph && node.Text.Contains("Note", StringComparison.Ordinal));
    }

    [Fact]
    public void ConvertToPdfA_LevelANeedsATaggedDocument()
    {
        var document = new PdfDocument();
        document.Pages.Add(PdfSize.A4);

        Assert.Throws<InvalidOperationException>(() => document.ConvertToPdfA(PdfAConformance.PdfA2A));
        Assert.Throws<InvalidOperationException>(() => document.ConvertToPdfA(PdfAConformance.PdfA1A));
        document.AutoTag();
        Assert.NotNull(document.ConvertToPdfA(PdfAConformance.PdfA3A));
    }

    [Fact]
    public void ExtractLayout_FindsTheHeadingsParagraphsListsTablesFiguresAndFooters()
    {
        var document = PdfDocument.Open(CreateUntaggedReport());

        var pages = document.ExtractLayout();

        var first = pages[0].Nodes;
        Assert.Equal([PdfLayoutNodeKind.Heading, PdfLayoutNodeKind.Paragraph, PdfLayoutNodeKind.List, PdfLayoutNodeKind.Table, PdfLayoutNodeKind.Figure, PdfLayoutNodeKind.Footer], first.Select(node => node.Kind));
        Assert.Equal(1, first[0].Level);
        Assert.Equal("Annual report", first[0].Text);
        Assert.Equal("This is the first paragraph of the report.\nIt continues on a second line.", first[1].Text);
        Assert.Equal(["- First item", "- Second item"], first[2].Children.Select(item => item.Text));
        Assert.All(first[2].Children, item => Assert.Equal(PdfLayoutNodeKind.ListItem, item.Kind));
        var cells = first[3].Children;
        Assert.Equal(["Name", "Value", "A", "1"], cells.Select(cell => cell.Text));
        Assert.Equal([(0, 0), (0, 1), (1, 0), (1, 1)], cells.Select(cell => (cell.Row, cell.Column)));
        Assert.NotNull(first[4].Image);
        Assert.Equal("Page 1", first[5].Text);
        Assert.Equal([PdfLayoutNodeKind.Paragraph, PdfLayoutNodeKind.Footer], pages[1].Nodes.Select(node => node.Kind));

        // A page alone has no footer: nothing repeats
        var single = document.Pages[0].ExtractLayout().Nodes;
        Assert.DoesNotContain(single, node => node.Kind == PdfLayoutNodeKind.Footer);
        Assert.Contains(single, node => node is { Kind: PdfLayoutNodeKind.Paragraph, Text: "Page 1" });
    }

    [Fact]
    public void Example_AutoTag()
    {
        var file = CreateUntaggedReport();
        using var before = PdfDocument.Open(file).Pages[0].Render(new PdfRenderOptions { UseSystemFonts = false });
        File.WriteAllBytes("untagged-report.pdf", file);

        #region Pdf_AutoTag
        var document = PdfDocument.Open("untagged-report.pdf");
        var result = document.AutoTag(new PdfAutoTagOptions
        {
            Language = "en-US",
            FigureAlternateText = image => "Company logo",
        });
        #endregion

        File.Delete("untagged-report.pdf");

        Assert.Equal(1, result.Headings);
        Assert.Equal(2, result.Paragraphs);
        Assert.Equal(1, result.Lists);
        Assert.Equal(1, result.Tables);
        Assert.Equal(1, result.Figures);
        Assert.Equal(0, result.FiguresWithoutAlternateText);
        Assert.True(result.Artifacts > 0);

        var read = PdfDocument.Open(document.ToByteArray());
        var root = Assert.Single(read.StructureTree.Elements);
        Assert.Equal(["H1", "P", "L", "Table", "Figure", "P"], root.Children.Select(element => element.Type));
        Assert.Equal("Company logo", root.Children[4].AlternateDescription);
        var table = root.Children[3];
        Assert.Equal(["TH", "TH"], table.Children[0].Children.Select(cell => cell.Type));
        Assert.Equal(PdfName.Create("Column"), table.Children[0].Children[0].GetAttribute("Table", "Scope"));
        Assert.Equal("en-US", read.Language);
        var report = PdfAccessibilityInspector.Inspect(read);
        Assert.DoesNotContain(report.Issues, issue => issue.Kind is PdfAccessibilityIssueKind.UntaggedContent or PdfAccessibilityIssueKind.MissingAlternateText);

        // The content is the same: only marked-content operators were added
        using var after = read.Pages[0].Render(new PdfRenderOptions { UseSystemFonts = false });
        for (var y = 0; y < before.Height; y++)
        {
            for (var x = 0; x < before.Width; x++)
            {
                if (before.Frames[0][x, y] != after.Frames[0][x, y])
                    Assert.Fail($"The pixel ({x}, {y}) changed");
            }
        }

        Assert.Equal(PdfDocument.Open(file).Pages[0].ExtractText(), read.Pages[0].ExtractText());
        Assert.Throws<InvalidOperationException>(() => read.AutoTag());
    }

    private static byte[] CreateUntaggedReport()
    {
        var page1 = string.Join('\n',
            "BT /F2 20 Tf 72 720 Td (Annual report) Tj ET",
            "BT /F1 11 Tf 72 690 Td (This is the first paragraph of the report.) Tj ET",
            "BT /F1 11 Tf 72 676 Td (It continues on a second line.) Tj ET",
            "BT /F1 11 Tf 72 640 Td (- First item) Tj ET",
            "BT /F1 11 Tf 72 626 Td (- Second item) Tj ET",
            "0.5 w 72 500 m 300 500 l S 72 520 m 300 520 l S 72 540 m 300 540 l S 72 500 m 72 540 l S 186 500 m 186 540 l S 300 500 m 300 540 l S",
            "BT /F1 11 Tf 80 526 Td (Name) Tj ET BT /F1 11 Tf 194 526 Td (Value) Tj ET",
            "BT /F1 11 Tf 80 506 Td (A) Tj ET BT /F1 11 Tf 194 506 Td (1) Tj ET",
            "q 50 0 0 50 72 400 cm BI /W 2 /H 2 /CS /G /BPC 8 ID \u0000\u00ff\u0000\u00ff EI Q",
            "BT /F1 9 Tf 280 30 Td (Page 1) Tj ET");
        var page2 = string.Join('\n',
            "BT /F1 11 Tf 72 720 Td (The second page has a paragraph.) Tj ET",
            "BT /F1 9 Tf 280 30 Td (Page 2) Tj ET");
        return new HandWrittenPdf()
            .Add(1, "<< /Type /Catalog /Pages 2 0 R >>")
            .Add(2, "<< /Type /Pages /Kids [3 0 R 4 0 R] /Count 2 /MediaBox [0 0 612 792] /Resources << /Font << /F1 5 0 R /F2 6 0 R >> >> >>")
            .Add(3, "<< /Type /Page /Parent 2 0 R /Contents 7 0 R >>")
            .Add(4, "<< /Type /Page /Parent 2 0 R /Contents 8 0 R >>")
            .Add(5, "<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica /Encoding /WinAnsiEncoding >>")
            .Add(6, "<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica-Bold /Encoding /WinAnsiEncoding >>")
            .Add(7, HandWrittenPdf.Stream(page1))
            .Add(8, HandWrittenPdf.Stream(page2))
            .ToArray();
    }

    [Fact]
    public void TheParentTreeMapsTheMarkedContentAndTheAnnotations()
    {
        var document = new PdfDocument();
        var root = document.StructureTree.AddElement("Document");
        document.StructureTree.MapRole("Heading", "H1");
        var heading = root.AddElement("Heading");
        var link = root.AddElement("Link");
        var page = document.Pages.Add(PdfSize.A4);
        var annotation = page.Annotations.AddLink(new PdfRectangle(0, 0, 10, 10), new Uri("https://example.com/"));
        link.AddAnnotation(annotation);
        page.CreateContentBuilder()
            .BeginStructureElement(heading).EndMarkedContent()
            .BeginStructureElement(link).EndMarkedContent()
            .BeginArtifact().EndMarkedContent()
            .BeginArtifact(PdfArtifactType.Background).EndMarkedContent();

        var read = PdfDocument.Open(document.ToByteArray(new PdfSaveOptions { CompressStreams = false }));

        var readPage = read.Pages[0];
        Assert.Equal("/Heading <</MCID 0>> BDC\nEMC\n/Link <</MCID 1>> BDC\nEMC\n/Artifact BMC\nEMC\n/Artifact <</Type /Background>> BDC\nEMC\n", Encoding.Latin1.GetString(readPage.GetContentData()));
        // The annotation was tagged first: it has the first key
        Assert.Equal(1, readPage.Dictionary.GetInteger(PdfName.Create("StructParents")));
        Assert.Equal("S", readPage.Dictionary.GetName(PdfName.Create("Tabs"))!.Value);
        Assert.Equal(0, readPage.Annotations[0].Dictionary.GetInteger(PdfName.Create("StructParent")));
        Assert.True(read.Catalog.Get<PdfDictionary>(PdfName.Create("MarkInfo"))!.GetBoolean(PdfName.Create("Marked")));
        Assert.Equal("H1", read.StructureTree.RoleMap["Heading"]);

        var treeRoot = read.Catalog.Get<PdfDictionary>(PdfName.Create("StructTreeRoot"))!;
        var nums = treeRoot.Get<PdfDictionary>(PdfName.Create("ParentTree"))!.Get<PdfArray>(PdfName.Create("Nums"))!;
        Assert.HasCount(4, nums);
        Assert.Same(read.StructureTree.Elements[0].Children[1].Dictionary, nums.GetResolved(1));
        var pageElements = Assert.IsType<PdfArray>(nums.GetResolved(3));
        Assert.Same(read.StructureTree.Elements[0].Children[0].Dictionary, pageElements.GetResolved(0));
        Assert.Same(read.StructureTree.Elements[0].Children[1].Dictionary, pageElements.GetResolved(1));
        Assert.Equal(2, treeRoot.GetInteger(PdfName.Create("ParentTreeNextKey")));
    }

    [Fact]
    public void TheStructureOfADocumentReadIsExtended()
    {
        var document = new PdfDocument();
        var element = document.StructureTree.AddElement("P");
        document.Pages.Add(PdfSize.A4).CreateContentBuilder().BeginStructureElement(element).EndMarkedContent();
        var read = PdfDocument.Open(document.ToByteArray());

        // The new content of the page follows the content it has: its marked-content identifier is the next one
        var added = read.StructureTree.AddElement("P");
        read.Pages[0].CreateContentBuilder().BeginStructureElement(added).EndMarkedContent();
        read.Pages.Add(PdfSize.A4).CreateContentBuilder().BeginStructureElement(added).EndMarkedContent();
        var saved = PdfDocument.Open(read.ToByteArray());

        Assert.HasCount(2, saved.StructureTree.Elements);
        var nums = saved.Catalog.Get<PdfDictionary>(PdfName.Create("StructTreeRoot"))!.Get<PdfDictionary>(PdfName.Create("ParentTree"))!.Get<PdfArray>(PdfName.Create("Nums"))!;
        Assert.HasCount(4, nums);
        Assert.HasCount(2, Assert.IsType<PdfArray>(nums.GetResolved(1)));
        Assert.Equal(1, saved.Pages[1].Dictionary.GetInteger(PdfName.Create("StructParents")));
        Assert.Contains("<</MCID 1>>", Encoding.Latin1.GetString(saved.Pages[0].GetContentData()), StringComparison.Ordinal);
    }

    [Fact]
    public void TheMarkedContentOfThePageOfAnElementIsItsIdentifier()
    {
        var document = new PdfDocument();
        var element = document.StructureTree.AddElement("P");
        var child = element.AddElement("Span");
        var pages = new[] { document.Pages.Add(PdfSize.A4), document.Pages.Add(PdfSize.A4) };
        foreach (var page in pages)
        {
            page.CreateContentBuilder().BeginStructureElement(element).EndMarkedContent().BeginStructureElement(element).EndMarkedContent();
        }

        pages[1].CreateContentBuilder().BeginStructureElement(child).EndMarkedContent();

        // The identifiers alone are those of the page of the element (/Pg); the content of the other page has its own page
        var read = PdfDocument.Open(document.ToByteArray());
        var paragraph = Assert.Single(read.StructureTree.Elements);
        Assert.Same(read.Pages[0].Dictionary, paragraph.Dictionary.GetResolved(PdfName.Create("Pg")));
        var kids = Assert.IsType<PdfArray>(paragraph.Dictionary[PdfName.Create("K")]);
        Assert.HasCount(5, kids);
        Assert.Same(Assert.Single(paragraph.Children).Dictionary, kids.GetResolved(0));
        Assert.Equal(0, Assert.IsType<PdfInteger>(kids[1]).Value);
        Assert.Equal(1, Assert.IsType<PdfInteger>(kids[2]).Value);
        for (var i = 0; i < 2; i++)
        {
            var reference = Assert.IsType<PdfDictionary>(kids[3 + i]);
            Assert.Same(read.Pages[1].Dictionary, reference.GetResolved(PdfName.Create("Pg")));
            Assert.Equal(i, reference.GetInteger(PdfName.Create("MCID")));
        }

        // A single kid is not in an array
        var span = Assert.Single(paragraph.Children).Dictionary;
        Assert.Same(read.Pages[1].Dictionary, span.GetResolved(PdfName.Create("Pg")));
        Assert.Equal(2, Assert.IsType<PdfInteger>(span[PdfName.Create("K")]).Value);

        // The content of a removed page is removed, with the page of the element
        read.Pages.RemoveAt(0);
        read = PdfDocument.Open(read.ToByteArray());
        paragraph = Assert.Single(read.StructureTree.Elements);
        Assert.Null(paragraph.Dictionary[PdfName.Create("Pg")]);
        Assert.HasCount(3, Assert.IsType<PdfArray>(paragraph.Dictionary[PdfName.Create("K")]));
    }

    [Fact]
    public void ThePageOfAnElementIsNotSetWhenItsContentDoesNotTellItsPage()
    {
        // The element of the file has a content without page
        var document = new PdfDocument();
        var element = document.StructureTree.AddElement("P");
        element.Dictionary[PdfName.Create("K")] = PdfInteger.Get(0);
        document.Pages.Add(PdfSize.A4).CreateContentBuilder().BeginStructureElement(element).EndMarkedContent();

        Assert.Null(element.Dictionary[PdfName.Create("Pg")]);
        var kids = Assert.IsType<PdfArray>(element.Dictionary[PdfName.Create("K")]);
        Assert.IsType<PdfInteger>(kids[0]);
        Assert.IsType<PdfDictionary>(kids[1]);
    }

    [Fact]
    public void TaggingNeedsThePageOfTheDocument()
    {
        var document = new PdfDocument();
        var other = new PdfDocument();
        var element = document.StructureTree.AddElement("P");

        Assert.Throws<InvalidOperationException>(() => document.CreateForm(new PdfRectangle(0, 0, 10, 10)).CreateContentBuilder().BeginStructureElement(element));
        Assert.Throws<ArgumentException>(() => other.Pages.Add(PdfSize.A4).CreateContentBuilder().BeginStructureElement(element));
    }

    [Theory]
    [InlineData(PdfAConformance.PdfA2B, PdfUAConformance.None, "is not embedded")]
    [InlineData(PdfAConformance.PdfA2A, PdfUAConformance.None, "needs a tagged document")]
    [InlineData(PdfAConformance.None, PdfUAConformance.PdfUA1, "needs the title")]
    [InlineData(PdfAConformance.None, PdfUAConformance.PdfUA1, "needs the language")]
    [InlineData(PdfAConformance.PdfA1B, PdfUAConformance.None, "is not embedded")]
    [InlineData(PdfAConformance.PdfA1A, PdfUAConformance.None, "needs a tagged document")]
    [InlineData(PdfAConformance.PdfA4F, PdfUAConformance.None, "PDF/A-4f needs at least one embedded file")]
    [InlineData(PdfAConformance.None, PdfUAConformance.PdfUA2, "needs the title")]
    [InlineData(PdfAConformance.PdfA2B, PdfUAConformance.PdfUA2, "cannot be combined with PDF/A-2")]
    public void TheRequirementsOfTheConformanceLevelsAreChecked(PdfAConformance pdfA, PdfUAConformance pdfUA, string message)
    {
        var document = new PdfDocument { PdfAConformance = pdfA, PdfUAConformance = pdfUA };
        document.Pages.Add(PdfSize.A4).CreateContentBuilder().DrawText("Text", PdfFont.GetStandardFont(PdfStandardFont.Helvetica), 12, 10, 10);

        var exception = Assert.Throws<InvalidOperationException>(() => document.ToByteArray());

        Assert.Contains(message, exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void PdfANeedsADocumentWithoutEncryptionInPdf17()
    {
        var document = new PdfDocument { PdfAConformance = PdfAConformance.PdfA3B };
        document.Pages.Add(PdfSize.A4);
        document.Encryption = new PdfEncryption("", "owner");
        Assert.Contains("encryption", Assert.Throws<InvalidOperationException>(() => document.ToByteArray()).Message, StringComparison.Ordinal);

        document.Encryption = null;
        document.Version = PdfVersion.Pdf20;
        Assert.Contains("based on PDF 1.7", Assert.Throws<InvalidOperationException>(() => document.ToByteArray()).Message, StringComparison.Ordinal);
    }

    [Fact]
    public void PdfA1IsAPdf14FileWithoutTransparency()
    {
        var font = PdfFont.Load(TestHarness.RepositoryPaths.Fonts / "noto-sans" / "NotoSans-Regular.subset.ttf");
        var document = new PdfDocument { PdfAConformance = PdfAConformance.PdfA1B };
        document.Pages.Add(PdfSize.A4).CreateContentBuilder().DrawText("AVATAR", font, 12, 10, 10);

        var pdf = document.ToByteArray();

        Assert.StartsWith("%PDF-1.4\n", Encoding.Latin1.GetString(pdf), StringComparison.Ordinal);
        var text = Encoding.Latin1.GetString(pdf);
        Assert.Contains("\nxref\n", text, StringComparison.Ordinal);
        Assert.DoesNotContain("/ObjStm", text, StringComparison.Ordinal);
        var read = PdfDocument.Open(pdf);
        Assert.Contains("<pdfaid:part>1</pdfaid:part>", Encoding.UTF8.GetString(read.GetXmpMetadata()!), StringComparison.Ordinal);

        // The CIDSet of the subset: the glyph 0 and the four glyphs of "AVATAR" (the high-order bit is the CID 0)
        var cidFont = read.Pages[0].Resources!.Get<PdfDictionary>(PdfNames.Font)!.Select(entry => (PdfDictionary)PdfReference.ResolveIfReference(entry.Value)).Single().Get<PdfArray>(PdfNames.DescendantFonts)!.GetResolved(0);
        var cidSet = ((PdfDictionary)cidFont).Get<PdfDictionary>(PdfNames.FontDescriptor)!.Get<PdfStream>(PdfName.Create("CIDSet"))!.GetDecodedData();
        Assert.Equal(0x80, cidSet[0] & 0x80);
        var glyphs = Enumerable.Range(0, cidSet.Length * 8).Count(cid => (cidSet[cid / 8] & (0x80 >> (cid % 8))) != 0);
        Assert.Equal(5, glyphs);

        // The output intent has an ICC profile of version 2, which converts as the sRGB profile of version 4
        var intent = (PdfDictionary)read.Catalog.Get<PdfArray>(PdfName.Create("OutputIntents"))!.GetResolved(0);
        var profile = new Imaging.Metadata.IccProfile(new Imaging.Metadata.MetadataBlob(intent.Get<PdfStream>(PdfName.Create("DestOutputProfile"))!.GetDecodedData()));
        Assert.Equal(2, profile.Version.Major);
        byte[] colors = [0, 0, 0, 255, 255, 255, 255, 0, 0, 0, 255, 0, 0, 0, 255, 128, 64, 200, 10, 240, 120];
        var converted = new byte[colors.Length];
        IccColorTransform.Create(profile, Imaging.Metadata.IccProfile.Srgb).Convert(colors, converted);
        for (var i = 0; i < colors.Length; i++)
        {
            Assert.True(Math.Abs(colors[i] - converted[i]) <= 1, $"Component {i}: {colors[i]} became {converted[i]}");
        }

        // A save that asks for another version is refused
        Assert.Throws<InvalidOperationException>(() => document.ToByteArray(new PdfSaveOptions { Version = PdfVersion.Pdf17 }));
    }

    [Theory]
    [InlineData(PdfAConformance.PdfA1B, "1.7", "PDF/A-1 is PDF 1.4: the requested version is 1.7")]
    [InlineData(PdfAConformance.PdfA2B, "2.0", "PDF/A-2 is based on PDF 1.7: the requested version is 2.0")]
    [InlineData(PdfAConformance.PdfA3B, "2.0", "PDF/A-3 is based on PDF 1.7: the requested version is 2.0")]
    [InlineData(PdfAConformance.PdfA4, "1.7", "PDF/A-4 is based on PDF 2.0: the requested version is 1.7")]
    public void PdfARefusesTheVersionsItIsNotBasedOn(PdfAConformance conformance, string version, string message)
    {
        Assert.True(PdfVersion.TryParse(version, out var requested));
        var document = new PdfDocument { PdfAConformance = conformance };
        document.Pages.Add(PdfSize.A4);

        foreach (var linearize in new[] { false, true })
        {
            var exception = Assert.Throws<InvalidOperationException>(() => document.ToByteArray(new PdfSaveOptions { Version = requested, Linearize = linearize }));
            Assert.Contains(message, exception.Message, StringComparison.Ordinal);
        }

        var levelVersion = conformance is PdfAConformance.PdfA1B ? PdfVersion.Pdf14 : conformance is PdfAConformance.PdfA4 ? PdfVersion.Pdf20 : PdfVersion.Pdf17;
        Assert.StartsWith("%PDF-" + levelVersion, Encoding.Latin1.GetString(document.ToByteArray(new PdfSaveOptions { Version = levelVersion })), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(PdfAConformance.PdfA1B, "1.4", false, null)]
    [InlineData(PdfAConformance.PdfA1B, "1.7", false, null)]
    [InlineData(PdfAConformance.PdfA1B, "1.7", true, "PDF/A-1 does not allow cross-reference streams")]
    [InlineData(PdfAConformance.PdfA1B, "2.0", false, "PDF/A-1 needs a header of PDF 1")]
    [InlineData(PdfAConformance.PdfA2B, "1.7", true, null)]
    [InlineData(PdfAConformance.PdfA2B, "2.0", true, "PDF/A-2 needs a header of PDF 1")]
    [InlineData(PdfAConformance.PdfA4, "1.7", false, "PDF/A-4 needs a header of PDF 2")]
    [InlineData(PdfAConformance.PdfA4, "2.0", true, null)]
    public void PdfAIncrementalSaveChecksTheOriginalFile(PdfAConformance conformance, string version, bool useXrefStream, string? message)
    {
        var file = new HandWrittenPdf { Header = "%PDF-" + version + "\n%âãÏÓ\n", UseXrefStream = useXrefStream }
            .Add(1, "<< /Type /Catalog /Pages 2 0 R >>")
            .Add(2, "<< /Type /Pages /Kids [3 0 R] /Count 1 >>")
            .Add(3, "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 100 100] >>");
        var document = PdfDocument.Open(file.ToArray());
        document.PdfAConformance = conformance;
        if (conformance != PdfAConformance.PdfA4)
        {
            document.Version = PdfVersion.Pdf14;
        }

        using var output = new MemoryStream();
        if (message is not null)
        {
            Assert.Contains(message, Assert.Throws<InvalidOperationException>(() => document.SaveIncremental(output)).Message, StringComparison.Ordinal);
            Assert.Equal(0, output.Length);

            // The full save writes the header and the cross-reference section of the level
            Assert.NotEmpty(document.ToByteArray());
            return;
        }

        document.SaveIncremental(output);

        // The updated file still meets the level
        var updated = PdfDocument.Open(output.ToArray());
        updated.PdfAConformance = conformance;
        updated.Information.Title = "Title";
        using var second = new MemoryStream();
        updated.SaveIncremental(second);
        Assert.Contains(">Title</rdf:li>", Encoding.UTF8.GetString(PdfDocument.Open(second.ToArray()).GetXmpMetadata()!), StringComparison.Ordinal);
    }

    [Fact]
    public void PdfA1RefusesTransparencyAndEmbeddedFiles()
    {
        var font = PdfFont.Load(TestHarness.RepositoryPaths.Fonts / "noto-sans" / "NotoSans-Regular.subset.ttf");
        using var image = Image.ImportPixelData<Rgba32>([new Rgba32(255, 0, 0, 128)], 1, 1);
        var document = new PdfDocument { PdfAConformance = PdfAConformance.PdfA1B };
        var page = document.Pages.Add(PdfSize.A4);
        page.CreateContentBuilder()
            .DrawText("Office", font, 12, 10, 10)
            .SetGraphicsState(new PdfExtGState { FillAlpha = 0.5, BlendMode = PdfBlendMode.Multiply })
            .DrawImage(PdfImage.FromImage(image), 0, 0, 10, 10);
        page.Annotations.AddFileAttachment(PdfRectangle.FromSize(0, 0, 10, 10), "a.txt", "A"u8);
        document.EmbeddedFiles.Add("b.txt", "B"u8);

        var message = Assert.Throws<InvalidOperationException>(() => document.ToByteArray()).Message;

        Assert.Contains("a constant alpha other than 1 (ca)", message, StringComparison.Ordinal);
        Assert.Contains("the blend mode Multiply", message, StringComparison.Ordinal);
        Assert.Contains("an image has a soft mask", message, StringComparison.Ordinal);
        Assert.Contains("does not allow embedded files", message, StringComparison.Ordinal);
        Assert.Contains("does not allow the FileAttachment annotations", message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(PdfAConformance.PdfA4E, "E")]
    [InlineData(PdfAConformance.PdfA4F, "F")]
    public void PdfA4EAndPdfA4FAreIdentified(PdfAConformance conformance, string level)
    {
        var document = new PdfDocument { PdfAConformance = conformance };
        document.Pages.Add(PdfSize.A4);
        if (conformance == PdfAConformance.PdfA4F)
        {
            document.EmbeddedFiles.Add("data.csv", "a,b"u8);
        }

        var read = PdfDocument.Open(document.ToByteArray());

        var xmp = Encoding.UTF8.GetString(read.GetXmpMetadata()!);
        Assert.Contains("<pdfaid:part>4</pdfaid:part>", xmp, StringComparison.Ordinal);
        Assert.Contains($"<pdfaid:conformance>{level}</pdfaid:conformance>", xmp, StringComparison.Ordinal);
        Assert.Equal(PdfVersion.Pdf20, read.Version);
        Assert.Null(read.Trailer[PdfNames.Info]);

        // PDF/A-4e, as PDF/A-4f, embeds files of any format; PDF/A-4 embeds PDF/A documents only
        if (conformance == PdfAConformance.PdfA4E)
        {
            document.EmbeddedFiles.Add("data.csv", "a,b"u8);
            Assert.Single(PdfDocument.Open(document.ToByteArray()).EmbeddedFiles);
            document.PdfAConformance = PdfAConformance.PdfA4;
            Assert.Contains("'data.csv' is not a PDF/A-1, PDF/A-2, PDF/A-4 document", Assert.Throws<InvalidOperationException>(() => document.ToByteArray()).Message, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void Example_PdfUA2()
    {
        var fontData = File.ReadAllBytes(TestHarness.RepositoryPaths.Fonts / "noto-sans" / "NotoSans-Regular.subset.ttf");

        #region Pdf_PdfUA2
        var font = PdfFont.Load(fontData);
        var document = new PdfDocument
        {
            PdfAConformance = PdfAConformance.PdfA4,
            PdfUAConformance = PdfUAConformance.PdfUA2,
            Language = "en-US",
        };
        document.Information.Title = "Annual report";

        // A single Document element, and headings H1 to H6
        var root = document.StructureTree.AddElement("Document");
        var heading = root.AddElement("H1");
        var page = document.Pages.Add(PdfSize.A4);
        page.CreateContentBuilder().BeginStructureElement(heading).DrawText("Results", font, 24, 60, 760).EndMarkedContent();

        // The destinations in the document go to structure elements
        document.Outlines.Add("Results", PdfDestination.Fit(page).WithStructureElement(heading));

        var pdf = document.ToByteArray();
        #endregion

        var read = PdfDocument.Open(pdf);
        Assert.Equal(PdfVersion.Pdf20, read.Version);
        var xmp = Encoding.UTF8.GetString(read.GetXmpMetadata()!);
        Assert.Contains("<pdfuaid:part>2</pdfuaid:part>", xmp, StringComparison.Ordinal);
        Assert.Contains("<pdfuaid:rev>2024</pdfuaid:rev>", xmp, StringComparison.Ordinal);
        Assert.DoesNotContain("pdfaExtension", xmp, StringComparison.Ordinal);

        // The Document and H1 elements are in the PDF 2.0 namespace
        var structureRoot = read.Catalog.Get<PdfDictionary>(PdfName.Create("StructTreeRoot"))!;
        var ns = Assert.IsType<PdfDictionary>(structureRoot.Get<PdfArray>(PdfName.Create("Namespaces"))!.GetResolved(0));
        Assert.Equal("http://iso.org/pdf2/ssn", ns.GetText(PdfName.Create("NS")));
        var document2 = read.StructureTree.Elements[0];
        Assert.Same(ns, document2.Dictionary.Get<PdfDictionary>(PdfName.Create("NS")));
        Assert.Same(ns, document2.Children[0].Dictionary.Get<PdfDictionary>(PdfName.Create("NS")));

        // The outline item has a GoTo action with the page and the structure element
        var item = read.Outlines[0];
        Assert.Same(read.Pages[0].Dictionary, item.Destination!.Page.Dictionary);
        Assert.Same(document2.Children[0].Dictionary, item.Destination.StructureElement!.Dictionary);
    }

    [Fact]
    public void PdfUA2ChecksTheStructureAndTheDestinations()
    {
        var font = PdfFont.Load(TestHarness.RepositoryPaths.Fonts / "noto-sans" / "NotoSans-Regular.subset.ttf");
        var document = new PdfDocument { PdfUAConformance = PdfUAConformance.PdfUA2, Language = "en" };
        document.Information.Title = "Title";
        document.StructureTree.MapRole("Heading", "H");
        var first = document.StructureTree.AddElement("Document");
        var heading = first.AddElement("Heading");
        first.AddElement("Note");
        document.StructureTree.AddElement("Part");
        var page = document.Pages.Add(PdfSize.A4);
        page.CreateContentBuilder().BeginStructureElement(heading).DrawText("Text", font, 12, 10, 10).EndMarkedContent();
        document.Outlines.Add("Page", PdfDestination.Fit(page));
        page.Annotations.AddLink(new PdfRectangle(0, 0, 10, 10), PdfDestination.Fit(page));
        document.EmbeddedFiles.Add("data.csv", "a,b"u8);

        var message = Assert.Throws<InvalidOperationException>(() => document.ToByteArray()).Message;

        Assert.Contains("needs a single Document element", message, StringComparison.Ordinal);
        Assert.Contains("does not allow the H structure type", message, StringComparison.Ordinal);
        Assert.Contains("does not allow the Note structure type", message, StringComparison.Ordinal);
        Assert.Contains("the outline item 'Page' goes to a page", message, StringComparison.Ordinal);
        Assert.Contains("a link goes to a page", message, StringComparison.Ordinal);
        Assert.Contains("the description of the embedded file 'data.csv'", message, StringComparison.Ordinal);
        Assert.Throws<ArgumentException>(() => PdfDestination.Fit(page).WithStructureElement(new PdfDocument().StructureTree.AddElement("P")));
    }

    [Fact]
    public void AnIncrementalSaveAsPdfUA2MakesAPdf20File()
    {
        var source = new PdfDocument { Language = "en", Version = PdfVersion.Pdf17 };
        source.Information.Title = "Title";
        source.StructureTree.AddElement("Document");
        source.Pages.Add(PdfSize.A4);
        var document = PdfDocument.Open(source.ToByteArray());
        Assert.Equal(PdfVersion.Pdf17, document.Version);
        document.PdfUAConformance = PdfUAConformance.PdfUA2;

        using var output = new MemoryStream();
        document.SaveIncremental(output);

        Assert.Equal(PdfVersion.Pdf20, PdfDocument.Open(output.ToArray()).Version);
        Assert.Contains("PDF/UA-2 is based on PDF 2.0: the requested version is 1.7", Assert.Throws<InvalidOperationException>(() => document.ToByteArray(new PdfSaveOptions { Version = PdfVersion.Pdf17 })).Message, StringComparison.Ordinal);
    }

    [Fact]
    public void ALinkToAStructureElementIsAGoToAction()
    {
        var document = new PdfDocument();
        var element = document.StructureTree.AddElement("H1");
        var page = document.Pages.Add(PdfSize.A4);
        page.Annotations.AddLink(new PdfRectangle(0, 0, 10, 10), PdfDestination.Xyz(page, 0, 500).WithStructureElement(element));

        var read = PdfDocument.Open(document.ToByteArray());

        var link = Assert.IsType<PdfLinkAnnotation>(read.Pages[0].Annotations[0]);
        Assert.Null(link.Dictionary[PdfNames.Dest]);
        var action = link.Dictionary.Get<PdfDictionary>(PdfNames.A)!;
        Assert.Equal("GoTo", action.GetName(PdfNames.S)!.Value);
        Assert.Same(read.StructureTree.Elements[0].Dictionary, action.Get<PdfArray>(PdfName.Create("SD"))!.GetResolved(0));
        Assert.Equal(PdfDestinationKind.Xyz, link.Destination!.Kind);
        Assert.Equal(500, link.Destination.Top);
        Assert.Same(read.StructureTree.Elements[0].Dictionary, link.Destination.StructureElement!.Dictionary);
    }

    [Fact]
    public void PdfA4KeepsTheInformationInTheMetadataOnly()
    {
        var document = new PdfDocument { PdfAConformance = PdfAConformance.PdfA4 };
        document.Information.Title = "Title";
        document.Pages.Add(PdfSize.A4).Annotations.AddLink(new PdfRectangle(0, 0, 10, 10), new Uri("https://example.com/"));

        var read = PdfDocument.Open(document.ToByteArray());

        Assert.Equal(PdfVersion.Pdf20, read.Version);
        Assert.Null(read.Trailer[PdfNames.Info]);
        Assert.Contains("<pdfaid:rev>2020</pdfaid:rev>", Encoding.UTF8.GetString(read.GetXmpMetadata()!), StringComparison.Ordinal);
        Assert.Equal(4, read.Pages[0].Annotations[0].Dictionary.GetInteger(PdfNames.F));
    }

    [Fact]
    public void Example_EmbeddedFiles()
    {
        #region Pdf_EmbeddedFiles
        var document = new PdfDocument();
        var page = document.Pages.Add(PdfSize.A4);

        // A file of the document: the name tree of the catalog, associated with the document
        var csv = "Product,Price\nBook,12\n"u8.ToArray();
        document.EmbeddedFiles.Add("prices.csv", csv, new PdfEmbeddedFileOptions
        {
            Description = "The prices of the table",
            MimeType = "text/csv",
            Relationship = PdfAssociatedFileRelationship.Data,
            ModificationDate = new DateTimeOffset(2026, 10, 24, 9, 30, 0, TimeSpan.Zero),
        });

        // A file of a page: a file attachment annotation, drawn as an icon
        page.Annotations.AddFileAttachment(PdfRectangle.FromSize(60, 700, 16, 20), "notes.txt", "Notes"u8, icon: PdfFileAttachmentIcon.Paperclip);

        var read = PdfDocument.Open(document.ToByteArray());
        var prices = read.EmbeddedFiles[0];
        var notes = ((PdfFileAttachmentAnnotation)read.Pages[0].Annotations[0]).File!;
        #endregion

        Assert.Equal("prices.csv", prices.FileName);
        Assert.Equal("The prices of the table", prices.Description);
        Assert.Equal("text/csv", prices.MimeType);
        Assert.Equal(PdfAssociatedFileRelationship.Data, prices.Relationship);
        Assert.Equal(new DateTimeOffset(2026, 10, 24, 9, 30, 0, TimeSpan.Zero), prices.ModificationDate);
        Assert.Null(prices.CreationDate);
        Assert.Equal(csv.Length, prices.Size);
        Assert.Equal(csv, prices.GetData());
        Assert.Same(prices.Dictionary, read.Catalog.Get<PdfArray>(PdfName.Create("AF"))!.GetResolved(0));

        Assert.Equal("notes.txt", notes.FileName);
        Assert.Equal("application/octet-stream", notes.MimeType);
        Assert.Equal(PdfAssociatedFileRelationship.Unspecified, notes.Relationship);
        Assert.Equal("Notes"u8.ToArray(), notes.GetData());
        var annotation = Assert.IsType<PdfFileAttachmentAnnotation>(read.Pages[0].Annotations[0]);
        Assert.Equal(PdfFileAttachmentIcon.Paperclip, annotation.Icon);
        Assert.Equal("notes.txt", annotation.Contents);
        Assert.NotNull(annotation.Dictionary.Get<PdfDictionary>(PdfName.Create("AP"))!.Get<PdfStream>(PdfNames.N));
        Assert.Same(notes.Dictionary, annotation.Dictionary.Get<PdfArray>(PdfName.Create("AF"))!.GetResolved(0));
        Assert.HasCount(1, read.EmbeddedFiles);
    }

    [Fact]
    public void TheNameTreeOfTheEmbeddedFilesIsSortedAndFilesAreRemoved()
    {
        var document = new PdfDocument();
        var b = document.EmbeddedFiles.Add("b.txt", "B"u8);
        document.EmbeddedFiles.Add("a.txt", "A"u8);
        document.Pages.Add(PdfSize.A4).Annotations.AddFileAttachment(PdfRectangle.FromSize(0, 0, 10, 10), b);

        Assert.Throws<ArgumentException>(() => document.EmbeddedFiles.Add("a.txt", "Other"u8));
        Assert.Throws<ArgumentException>(() => document.EmbeddedFiles.Add("", "Empty"u8));
        Assert.Throws<ArgumentException>(() => document.EmbeddedFiles.Add("c.txt", "C"u8, new PdfEmbeddedFileOptions { MimeType = "text plain" }));
        Assert.Throws<ArgumentException>(() => new PdfDocument().Pages.Add(PdfSize.A4).Annotations.AddFileAttachment(PdfRectangle.FromSize(0, 0, 10, 10), b));

        var read = PdfDocument.Open(document.ToByteArray());
        var tree = read.Catalog.Get<PdfDictionary>(PdfNames.Names)!.Get<PdfDictionary>(PdfName.Create("EmbeddedFiles"))!;
        var names = tree.Get<PdfArray>(PdfNames.Names)!;
        Assert.Equal(["a.txt", "b.txt"], [((PdfString)names.GetResolved(0)).ToText(), ((PdfString)names.GetResolved(2)).ToText()]);
        Assert.Equal(["a.txt", "b.txt"], read.EmbeddedFiles.Select(file => file.FileName));

        // The page keeps its file: the file of the name tree is removed from the tree and from the associated files
        var removed = read.EmbeddedFiles[1];
        Assert.True(read.EmbeddedFiles.Remove(removed));
        Assert.False(read.EmbeddedFiles.Remove(removed));
        Assert.True(read.EmbeddedFiles.Remove(read.EmbeddedFiles[0]));
        var saved = PdfDocument.Open(read.ToByteArray());
        Assert.Empty(saved.EmbeddedFiles);
        Assert.Null(saved.Catalog[PdfNames.Names]);
        Assert.Null(saved.Catalog[PdfName.Create("AF")]);
        Assert.Equal("B"u8.ToArray(), ((PdfFileAttachmentAnnotation)saved.Pages[0].Annotations[0]).File!.GetData());
    }

    [Fact]
    public void TheEmbeddedFilesOfAFileAreRead()
    {
        // A name tree of two levels with limits, a file with /F only and a file without embedded file stream
        var file = HandWrittenPdf.CreateSimple()
            .Add(1, "<< /Type /Catalog /Pages 2 0 R /Names << /EmbeddedFiles 6 0 R >> >>")
            .Add(6, "<< /Kids [7 0 R 8 0 R] >>")
            .Add(7, "<< /Limits [(a.txt) (a.txt)] /Names [(a.txt) 9 0 R] >>")
            .Add(8, "<< /Limits [(b.txt) (c.txt)] /Names [(b.txt) << /Type /Filespec /F (external.txt) >> (c.txt) 10 0 R] >>")
            .Add(9, "<< /Type /Filespec /F (a.txt) /Desc (First) /AFRelationship /Source /EF << /F 11 0 R >> >>")
            .Add(10, "<< /Type /Filespec /UF (\\376\\377\\000\\351\\000.\\000t) /EF << /F 12 0 R >> >>")
            .Add(11, HandWrittenPdf.Stream("Hello", " /Type /EmbeddedFile /Subtype /text#2Fplain /Params << /Size 5 /CreationDate (D:20260102030405Z) >>"))
            .Add(12, HandWrittenPdf.Stream("Bonjour"));

        var document = PdfDocument.Open(file.ToArray());

        Assert.Equal(["a.txt", "external.txt", "\u00E9.t"], document.EmbeddedFiles.Select(f => f.FileName));
        var first = document.EmbeddedFiles[0];
        Assert.Equal("First", first.Description);
        Assert.Equal("text/plain", first.MimeType);
        Assert.Equal(PdfAssociatedFileRelationship.Source, first.Relationship);
        Assert.Equal(new DateTimeOffset(2026, 1, 2, 3, 4, 5, TimeSpan.Zero), first.CreationDate);
        Assert.Equal(5, first.Size);
        Assert.Equal("Hello"u8.ToArray(), first.GetData());
        Assert.Throws<InvalidPdfContentException>(() => document.EmbeddedFiles[1].GetData());
        Assert.Null(document.EmbeddedFiles[2].MimeType);
        Assert.Null(document.EmbeddedFiles[2].Size);
        Assert.Equal("Bonjour"u8.ToArray(), document.EmbeddedFiles[2].GetData());
    }

    [Fact]
    public void TheEmbeddedFilesAreReadWithTheLimitsOfTheDocument()
    {
        const int Limit = 1024 * 1024;
        var embedded = new PdfDocument();
        embedded.Pages.Add(PdfSize.A4);
        var metadata = new PdfStream();
        metadata.SetData(new byte[64 * Limit]);
        embedded.Catalog[PdfNames.Metadata] = embedded.Objects.Add(metadata);
        var document = new PdfDocument();
        document.Pages.Add(PdfSize.A4);
        document.EmbeddedFiles.Add("embedded.pdf", embedded.ToByteArray());
        var file = document.ToByteArray();

        var read = PdfDocument.Open(file, new PdfReadOptions { MaxDecodedStreamLength = Limit });
        read.PdfAConformance = PdfAConformance.PdfA2B;
        var before = GC.GetAllocatedBytesForCurrentThread();
        var message = Assert.Throws<InvalidOperationException>(() => read.ToByteArray()).Message;
        var allocated = GC.GetAllocatedBytesForCurrentThread() - before;

        Assert.Contains("The embedded file 'embedded.pdf' is not a PDF/A-1, PDF/A-2 document", message, StringComparison.Ordinal);
        Assert.True(allocated < 16 * Limit, $"{allocated} bytes allocated");
    }

    [Fact]
    public void PdfA2EmbedsPdfADocumentsOnly()
    {
        var font = PdfFont.Load(TestHarness.RepositoryPaths.Fonts / "noto-sans" / "NotoSans-Regular.subset.ttf");
        var archived = new PdfDocument { PdfAConformance = PdfAConformance.PdfA2B };
        archived.Pages.Add(PdfSize.A4).CreateContentBuilder().DrawText("Archived", font, 12, 10, 10);
        var document = new PdfDocument { PdfAConformance = PdfAConformance.PdfA2B };
        document.Pages.Add(PdfSize.A4).CreateContentBuilder().DrawText("Text", font, 12, 10, 10);
        document.EmbeddedFiles.Add("archived.pdf", archived.ToByteArray(), new PdfEmbeddedFileOptions { MimeType = "application/pdf" });
        Assert.NotEmpty(document.ToByteArray());

        document.EmbeddedFiles.Add("plain.pdf", new PdfDocument().ToByteArray());
        document.EmbeddedFiles.Add("data.csv", "a,b"u8);
        var message = Assert.Throws<InvalidOperationException>(() => document.ToByteArray()).Message;
        Assert.Contains("'plain.pdf' is not a PDF/A-1, PDF/A-2 document", message, StringComparison.Ordinal);
        Assert.Contains("'data.csv' is not a PDF/A-1, PDF/A-2 document", message, StringComparison.Ordinal);
        Assert.DoesNotContain("archived.pdf", message, StringComparison.Ordinal);

        // PDF/A-3 embeds any file
        document.PdfAConformance = PdfAConformance.PdfA3B;
        Assert.NotEmpty(document.ToByteArray());
    }

    [Fact]
    public void Example_OutlineAndLinks()
    {
        #region Pdf_OutlineAndLinks
        var document = new PdfDocument();
        var cover = document.Pages.Add(PdfSize.A4);
        var content = document.Pages.Add(PdfSize.A4);

        var chapter = document.Outlines.Add("Chapter 1", PdfDestination.Fit(content));
        chapter.Children.Add("Section 1.1", PdfDestination.Xyz(content, left: 0, top: 500));

        cover.Annotations.AddLink(new PdfRectangle(50, 50, 250, 80), PdfDestination.Fit(content));
        cover.Annotations.AddLink(new PdfRectangle(50, 100, 250, 130), new Uri("https://www.meziantou.net"));
        #endregion

        var read = PdfDocument.Open(document.ToByteArray());
        Assert.Equal("Chapter 1", read.Outlines[0].Title);
        Assert.Equal(2, read.Pages[0].Annotations.Count);
    }

    [Fact]
    public void Example_LowLevelObjects()
    {
        #region Pdf_LowLevelObjects
        var document = new PdfDocument();
        document.Pages.Add(PdfSize.Letter);

        // The catalog is a dictionary of the object model: entries the API has no member for can be set directly
        document.Catalog[PdfName.Create("PageLayout")] = PdfName.Create("TwoColumnLeft");
        var viewerPreferences = new PdfDictionary
        {
            [PdfName.Create("DisplayDocTitle")] = PdfBoolean.True,
        };
        document.Catalog[PdfName.Create("ViewerPreferences")] = document.Objects.Add(viewerPreferences);
        #endregion

        var read = PdfDocument.Open(document.ToByteArray());
        Assert.Equal("TwoColumnLeft", read.Catalog.GetName(PdfName.Create("PageLayout"))?.Value);
        Assert.True(read.Catalog.Get<PdfDictionary>(PdfName.Create("ViewerPreferences"))!.GetBoolean(PdfName.Create("DisplayDocTitle")));
    }

    [Fact]
    public void NewDocumentHasACatalogAndAnEmptyPageTree()
    {
        var document = new PdfDocument();

        Assert.Empty(document.Pages);
        Assert.True(document.Catalog.IsType(PdfName.Create("Catalog")));
        Assert.Equal(PdfVersion.Pdf17, document.Version);
        Assert.Empty(PdfDocument.Open(document.ToByteArray()).Pages);
    }

    [Fact]
    public void InsertAndRemovePages()
    {
        var document = new PdfDocument();
        var a = document.Pages.Add(new PdfSize(100, 100));
        var c = document.Pages.Add(new PdfSize(300, 300));
        var b = document.Pages.Insert(1, new PdfSize(200, 200));

        Assert.Equal([a, b, c], document.Pages);
        document.Pages.RemoveAt(0);

        var read = PdfDocument.Open(document.ToByteArray());
        Assert.Equal([200.0, 300.0], read.Pages.Select(p => p.MediaBox.Width));
        Assert.Equal(2, read.Catalog.Get<PdfDictionary>(PdfName.Create("Pages"))!.GetInteger(PdfName.Create("Count")));
    }

    [Fact]
    public void AddPageToADocumentRead()
    {
        var document = PdfDocument.Open(HandWrittenPdf.CreateSimple().ToArray());
        document.Pages.Add(PdfSize.A5).CreateContentBuilder().DrawText("Added", PdfFont.GetStandardFont(PdfStandardFont.Courier), 10, 10, 10);

        var read = PdfDocument.Open(document.ToByteArray());

        Assert.Equal(2, read.Pages.Count);
        Assert.Equal("Hello", read.Pages[0].ExtractText());
        Assert.Equal("Added", read.Pages[1].ExtractText());
    }

    [Fact]
    public void ContentAddedToAPageReadIsIsolated()
    {
        var file = new HandWrittenPdf()
            .Add(1, "<< /Type /Catalog /Pages 2 0 R >>")
            .Add(2, "<< /Type /Pages /Kids [3 0 R] /Count 1 /Resources << /Font << /F1 5 0 R >> >> >>")
            .Add(3, "<< /Type /Page /Parent 2 0 R /Contents 4 0 R >>")
            .Add(4, HandWrittenPdf.Stream("2 0 0 2 0 0 cm BT /F1 10 Tf (Old) Tj ET"))
            .Add(5, "<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica >>");
        var document = PdfDocument.Open(file.ToArray());

        document.Pages[0].CreateContentBuilder().DrawText("New", PdfFont.GetStandardFont(PdfStandardFont.Helvetica), 10, 0, 100);

        var content = Encoding.ASCII.GetString(document.Pages[0].GetContentData());
        Assert.StartsWith("q\n\n2 0 0 2 0 0 cm", content, StringComparison.Ordinal);
        Assert.Contains("Q\nBT\n", content, StringComparison.Ordinal);

        // The inherited resources were copied to the page before the new font was added
        var resources = document.Pages[0].Dictionary.Get<PdfDictionary>(PdfName.Create("Resources"))!;
        Assert.Equal(2, resources.Get<PdfDictionary>(PdfName.Create("Font"))!.Count);
        Assert.Equal(1, document.Catalog.Get<PdfDictionary>(PdfName.Create("Pages"))!.Get<PdfDictionary>(PdfName.Create("Resources"))!.Get<PdfDictionary>(PdfName.Create("Font"))!.Count);
        Assert.Equal("Old\nNew", document.Pages[0].ExtractText());
    }

    [Fact]
    public void InformationDictionary()
    {
        var document = new PdfDocument();
        Assert.Null(document.Information.Dictionary);

        document.Information.Title = "T";
        document.Information.Subject = "S";
        document.Information.Keywords = "K";
        document.Information.Creator = "C";
        document.Information.Producer = "P";
        document.Information.ModificationDate = new DateTimeOffset(2020, 2, 29, 23, 59, 58, TimeSpan.Zero);
        document.Information.SetText("Custom", "Value");
        document.Information.Subject = null;

        var read = PdfDocument.Open(document.ToByteArray()).Information;
        Assert.Equal("T", read.Title);
        Assert.Null(read.Subject);
        Assert.Equal("K", read.Keywords);
        Assert.Equal("C", read.Creator);
        Assert.Equal("P", read.Producer);
        Assert.Equal(new DateTimeOffset(2020, 2, 29, 23, 59, 58, TimeSpan.Zero), read.ModificationDate);
        Assert.Equal("Value", read.GetText("Custom"));
        Assert.Equal("D:20200229235958Z", read.Dictionary!.GetText(PdfName.Create("ModDate")));
    }

    [Fact]
    public void XmpMetadataFromTheInformation()
    {
        var document = new PdfDocument();
        document.Information.Title = "A & B";
        document.Information.Author = "Me";
        document.Information.CreationDate = new DateTimeOffset(2021, 3, 4, 5, 6, 7, TimeSpan.FromHours(2));
        document.UpdateXmpMetadata();

        var read = PdfDocument.Open(document.ToByteArray());
        var xmp = Encoding.UTF8.GetString(read.GetXmpMetadata()!);

        Assert.StartsWith("<?xpacket begin=\"\uFEFF\"", xmp, StringComparison.Ordinal);
        Assert.Contains("<rdf:li xml:lang=\"x-default\">A &amp; B</rdf:li>", xmp, StringComparison.Ordinal);
        Assert.Contains("<rdf:li>Me</rdf:li>", xmp, StringComparison.Ordinal);
        Assert.Contains("<xmp:CreateDate>2021-03-04T05:06:07+02:00</xmp:CreateDate>", xmp, StringComparison.Ordinal);
        Assert.EndsWith("<?xpacket end=\"w\"?>", xmp, StringComparison.Ordinal);

        // The metadata stream is not compressed, so that tools that do not read PDF can find it
        Assert.Contains("<x:xmpmeta", Encoding.Latin1.GetString(document.ToByteArray()), StringComparison.Ordinal);
        read.RemoveXmpMetadata();
        Assert.Null(read.GetXmpMetadata());
    }

    [Fact]
    public void XmpMetadataKeepsTheLineBreaksOfTheInformation()
    {
        const string Text = "a\r\nb\rc\nd\te";
        foreach (var conformance in new[] { PdfAConformance.PdfA2B, PdfAConformance.PdfA4 })
        {
            var document = new PdfDocument { PdfAConformance = conformance };
            document.Information.Title = Text;
            document.Information.Subject = Text;
            document.Information.Author = Text;
            document.Information.Keywords = Text;
            document.Pages.Add(PdfSize.A5);

            var read = PdfDocument.Open(document.ToByteArray());

            // PDF/A-4 has the information in the packet only
            Assert.Equal(conformance == PdfAConformance.PdfA4 ? null : Text, read.Information.Subject);
            using var stream = new MemoryStream(read.GetXmpMetadata()!);
            var packet = System.Xml.Linq.XDocument.Load(stream, System.Xml.Linq.LoadOptions.PreserveWhitespace);
            Assert.HasCount(4, packet.Descendants().Where(element => !element.HasElements && element.Value == Text));
        }
    }

    [Fact]
    public void XmpMetadataReplacesTheCharactersXmlDoesNotAllow()
    {
        var document = new PdfDocument();
        document.Information.Title = "A\u0001B";
        document.Information.Author = "C\uD800D";
        document.Information.Subject = "\U0001F600";
        document.UpdateXmpMetadata();

        var xmp = Encoding.UTF8.GetString(document.GetXmpMetadata()!);
        Assert.Contains("<rdf:li xml:lang=\"x-default\">A�B</rdf:li>", xmp, StringComparison.Ordinal);
        Assert.Contains("<rdf:li>C�D</rdf:li>", xmp, StringComparison.Ordinal);
        Assert.Contains("\U0001F600", xmp, StringComparison.Ordinal);

        // PDF/A-4 has no information dictionary: the packet has the replacement character
        var pdfA4 = new PdfDocument { PdfAConformance = PdfAConformance.PdfA4 };
        pdfA4.Information.Title = "A\u0001B";
        pdfA4.Pages.Add(PdfSize.A4);
        Assert.Contains("A�B", Encoding.UTF8.GetString(PdfDocument.Open(pdfA4.ToByteArray()).GetXmpMetadata()!), StringComparison.Ordinal);

        // PDF/A-2 needs the information dictionary and the packet to agree: the save is refused
        var pdfA2 = new PdfDocument { PdfAConformance = PdfAConformance.PdfA2B };
        pdfA2.Information.Title = "A\u0001B";
        pdfA2.Pages.Add(PdfSize.A4);
        Assert.Contains("the Title has a character that XML does not allow", Assert.Throws<InvalidOperationException>(() => pdfA2.ToByteArray()).Message, StringComparison.Ordinal);
    }

    [Fact]
    public void ConformanceSavesKeepTheXmpStreamWhenTheMetadataDoesNotChange()
    {
        var document = new PdfDocument { PdfAConformance = PdfAConformance.PdfA2B };
        document.Information.Title = "Archived";
        document.Pages.Add(PdfSize.A4);
        var original = document.ToByteArray();
        Assert.Equal(original, document.ToByteArray());

        var read = PdfDocument.Open(original);
        read.PdfAConformance = PdfAConformance.PdfA2B;
        var metadata = Assert.IsType<PdfReference>(read.Catalog[PdfNames.Metadata]);
        using var unchanged = new MemoryStream();
        read.SaveIncremental(unchanged);
        Assert.DoesNotContain("xmpmeta", Encoding.Latin1.GetString(unchanged.ToArray().AsSpan(original.Length)), StringComparison.Ordinal);

        // A change updates the existing stream: the incremental update has no new object for it
        read.Information.Title = "Changed";
        using var changed = new MemoryStream();
        read.SaveIncremental(changed);
        var updated = PdfDocument.Open(changed.ToArray());
        Assert.Equal(metadata.ObjectNumber, Assert.IsType<PdfReference>(updated.Catalog[PdfNames.Metadata]).ObjectNumber);
        Assert.Contains("Changed", Encoding.UTF8.GetString(updated.GetXmpMetadata()!), StringComparison.Ordinal);
    }

    [Fact]
    public void PdfA4KeepsTheMetadataWhenItIsSavedAgain()
    {
        var document = new PdfDocument { PdfAConformance = PdfAConformance.PdfA4 };
        document.Pages.Add(PdfSize.A4);
        var information = document.Information;
        information.Title = "Title";
        information.Author = "Author";
        information.Subject = "Subject";
        information.Keywords = "a, b";
        information.Creator = "Creator";
        information.Producer = "Producer";
        information.CreationDate = new DateTimeOffset(2026, 1, 2, 3, 4, 5, TimeSpan.FromHours(2));
        information.ModificationDate = new DateTimeOffset(2026, 6, 7, 8, 9, 10, TimeSpan.Zero);
        information.Trapped = PdfTrapped.False;
        var original = document.ToByteArray();

        var read = PdfDocument.Open(original);
        Assert.Null(read.Information.Dictionary);
        read.PdfAConformance = PdfAConformance.PdfA4;
        var again = PdfDocument.Open(read.ToByteArray());

        Assert.Equal(GetXmp(PdfDocument.Open(original)), GetXmp(again));
        Assert.Null(again.Information.Dictionary);

        // PDF/A-2 has a document information dictionary: it gets the values of the packet
        again.PdfAConformance = PdfAConformance.None;
        Assert.True(again.ConvertToPdfA(PdfAConformance.PdfA2B, new PdfAConversionOptions { KeepXmpMetadata = true }).Succeeded);
        var converted = PdfDocument.Open(again.ToByteArray());
        Assert.Equal("Title", converted.Information.Title);
        Assert.Equal("Author", converted.Information.Author);
        Assert.Equal("Subject", converted.Information.Subject);
        Assert.Equal("a, b", converted.Information.Keywords);
        Assert.Equal("Creator", converted.Information.Creator);
        Assert.Equal("Producer", converted.Information.Producer);
        Assert.Equal(information.CreationDate, converted.Information.CreationDate);
        Assert.Equal(information.ModificationDate, converted.Information.ModificationDate);
        Assert.Contains(">Title</rdf:li>", GetXmp(converted), StringComparison.Ordinal);

        // A value set to null is removed from both
        converted.PdfAConformance = PdfAConformance.PdfA2B;
        converted.Information.Title = null;
        converted.Information.CreationDate = null;
        var removed = PdfDocument.Open(converted.ToByteArray());
        Assert.Null(removed.Information.Title);
        Assert.DoesNotContain("dc:title", GetXmp(removed), StringComparison.Ordinal);
        Assert.DoesNotContain("CreateDate", GetXmp(removed), StringComparison.Ordinal);
        Assert.Contains(">Author</rdf:li>", GetXmp(removed), StringComparison.Ordinal);

        static string GetXmp(PdfDocument document) => Encoding.UTF8.GetString(document.GetXmpMetadata()!);
    }

    [Fact]
    public void ConformanceSavesKeepTheInformationThatOnlyTheXmpMetadataHas()
    {
        const string Packet = """
            <x:xmpmeta xmlns:x="adobe:ns:meta/">
             <rdf:RDF xmlns:rdf="http://www.w3.org/1999/02/22-rdf-syntax-ns#">
              <rdf:Description rdf:about="" xmlns:dc="http://purl.org/dc/elements/1.1/" xmlns:xmp="http://ns.adobe.com/xap/1.0/" xmlns:pdf="http://ns.adobe.com/pdf/1.3/" pdf:Producer="Tool" xmp:ModifyDate="not a date">
               <dc:title><rdf:Alt><rdf:li xml:lang="fr">Titre</rdf:li><rdf:li xml:lang="x-default">Title</rdf:li></rdf:Alt></dc:title>
               <dc:creator><rdf:Seq><rdf:li>Jane</rdf:li><rdf:li>John</rdf:li></rdf:Seq></dc:creator>
               <dc:description>Plain</dc:description>
               <xmp:CreateDate>2026-01</xmp:CreateDate>
              </rdf:Description>
             </rdf:RDF>
            </x:xmpmeta>
            """;
        System.Xml.Linq.XNamespace dc = "http://purl.org/dc/elements/1.1/";
        System.Xml.Linq.XNamespace rdf = "http://www.w3.org/1999/02/22-rdf-syntax-ns#";
        System.Xml.Linq.XNamespace xmp = "http://ns.adobe.com/xap/1.0/";
        System.Xml.Linq.XNamespace pdf = "http://ns.adobe.com/pdf/1.3/";
        var document = new PdfDocument { PdfAConformance = PdfAConformance.PdfA2B };
        document.Pages.Add(PdfSize.A4);
        document.SetXmpMetadata(Encoding.UTF8.GetBytes(Packet));

        // The second save has the title in the information too: the other languages are still kept
        for (var i = 0; i < 2; i++)
        {
            document = PdfDocument.Open(document.ToByteArray());
            document.PdfAConformance = PdfAConformance.PdfA2B;
            var metadata = System.Xml.Linq.XDocument.Parse(Encoding.UTF8.GetString(document.GetXmpMetadata()!));
            Assert.Equal(["Title", "Titre"], metadata.Descendants(dc + "title").Single().Descendants(rdf + "li").Select(item => item.Value));
            Assert.Equal(["Jane", "John"], metadata.Descendants(dc + "creator").Single().Descendants(rdf + "li").Select(item => item.Value));
            Assert.Equal("x-default", metadata.Descendants(dc + "description").Single().Descendants(rdf + "li").Single().Attribute(System.Xml.Linq.XNamespace.Xml + "lang")!.Value);
            Assert.Equal("2026-01", metadata.Descendants(xmp + "CreateDate").Single().Value);
            Assert.Empty(metadata.Descendants(xmp + "ModifyDate"));
            Assert.Equal("Tool", metadata.Descendants(pdf + "Producer").Single().Value);
        }

        // The dictionary cannot hold a list of authors, nor a date without day
        Assert.Equal("Title", document.Information.Title);
        Assert.Equal("Plain", document.Information.Subject);
        Assert.Equal("Tool", document.Information.Producer);
        Assert.Null(document.Information.Author);
        Assert.Null(document.Information.CreationDate);

        // PDF/UA accepts the title of the packet
        document = new PdfDocument { PdfUAConformance = PdfUAConformance.PdfUA1 };
        document.Pages.Add(PdfSize.A4);
        document.SetXmpMetadata(Encoding.UTF8.GetBytes(Packet));
        Assert.DoesNotContain("title", Assert.Throws<InvalidOperationException>(() => document.ToByteArray()).Message, StringComparison.Ordinal);
        document.Information.Title = null;
        Assert.Contains("PDF/UA needs the title", Assert.Throws<InvalidOperationException>(() => document.ToByteArray()).Message, StringComparison.Ordinal);
    }

    [Fact]
    public void ConformanceSavesKeepTheCustomXmpSchemas()
    {
        const string Packet = """
            <?xpacket begin="" id="W5M0MpCehiHzreSzNTczkc9d"?>
            <x:xmpmeta xmlns:x="adobe:ns:meta/">
             <rdf:RDF xmlns:rdf="http://www.w3.org/1999/02/22-rdf-syntax-ns#">
              <rdf:Description rdf:about="" xmlns:fx="urn:factur-x:pdfa:CrossIndustryDocument:invoice:1p0#" xmlns:pdfaid="http://www.aiim.org/pdfa/ns/id/" xmlns:dc="http://purl.org/dc/elements/1.1/" pdfaid:part="2" fx:Version="1.0">
               <dc:title><rdf:Alt><rdf:li xml:lang="x-default">Old title</rdf:li></rdf:Alt></dc:title>
               <fx:DocumentType>INVOICE</fx:DocumentType>
              </rdf:Description>
              <rdf:Description rdf:about="" xmlns:pdfaExtension="http://www.aiim.org/pdfa/ns/extension/" xmlns:pdfaSchema="http://www.aiim.org/pdfa/ns/schema#" xmlns:pdfaProperty="http://www.aiim.org/pdfa/ns/property#">
               <pdfaExtension:schemas>
                <rdf:Bag>
                 <rdf:li rdf:parseType="Resource">
                  <pdfaSchema:schema>Factur-X PDFA Extension Schema</pdfaSchema:schema>
                  <pdfaSchema:namespaceURI>urn:factur-x:pdfa:CrossIndustryDocument:invoice:1p0#</pdfaSchema:namespaceURI>
                  <pdfaSchema:prefix>fx</pdfaSchema:prefix>
                 </rdf:li>
                </rdf:Bag>
               </pdfaExtension:schemas>
              </rdf:Description>
             </rdf:RDF>
            </x:xmpmeta>
            <?xpacket end="w"?>
            """;
        var document = new PdfDocument { PdfAConformance = PdfAConformance.PdfA3B };
        document.Information.Title = "Invoice";
        document.Pages.Add(PdfSize.A4);
        document.SetXmpMetadata(Encoding.UTF8.GetBytes(Packet));

        var xmp = System.Xml.Linq.XDocument.Parse(Encoding.UTF8.GetString(PdfDocument.Open(document.ToByteArray()).GetXmpMetadata()!));

        System.Xml.Linq.XNamespace fx = "urn:factur-x:pdfa:CrossIndustryDocument:invoice:1p0#";
        System.Xml.Linq.XNamespace pdfaid = "http://www.aiim.org/pdfa/ns/id/";
        System.Xml.Linq.XNamespace pdfaSchema = "http://www.aiim.org/pdfa/ns/schema#";
        System.Xml.Linq.XNamespace dc = "http://purl.org/dc/elements/1.1/";
        Assert.Equal("INVOICE", xmp.Descendants(fx + "DocumentType").Single().Value);
        Assert.Equal("1.0", xmp.Descendants(fx + "Version").Single().Value);
        Assert.Equal("3", xmp.Descendants(pdfaid + "part").Single().Value);
        Assert.Equal("Invoice", xmp.Descendants(dc + "title").Single().Value);
        Assert.Equal("fx", xmp.Descendants(pdfaSchema + "prefix").Single().Value);
        Assert.Equal("pdfaSchema", xmp.Descendants(pdfaSchema + "prefix").Single().GetPrefixOfNamespace(pdfaSchema));
    }

    [Theory]
    [InlineData("<rdf:Description rdf:about='' xmlns='urn:custom'><Reference>42</Reference></rdf:Description>")]
    [InlineData("<r:Description xmlns:r='http://www.w3.org/1999/02/22-rdf-syntax-ns#' r:about='' xmlns:rdf='urn:custom'><rdf:Reference>42</rdf:Reference></r:Description>")]
    [InlineData("<rdf:Description rdf:about='' xmlns:x='urn:custom'><x:Reference>42</x:Reference></rdf:Description>")]
    public void ConformanceSavesKeepTheXmpPropertiesWhateverTheirPrefix(string description)
    {
        var document = new PdfDocument { PdfAConformance = PdfAConformance.PdfA4 };
        document.Pages.Add(PdfSize.A4);
        document.SetXmpMetadata(Encoding.UTF8.GetBytes("<x:xmpmeta xmlns:x='adobe:ns:meta/'><rdf:RDF xmlns:rdf='http://www.w3.org/1999/02/22-rdf-syntax-ns#'>" + description + "</rdf:RDF></x:xmpmeta>"));

        var xmp = System.Xml.Linq.XDocument.Parse(Encoding.UTF8.GetString(PdfDocument.Open(document.ToByteArray()).GetXmpMetadata()!));

        Assert.Equal("42", xmp.Descendants(System.Xml.Linq.XName.Get("Reference", "urn:custom")).Single().Value);
        Assert.Equal("4", xmp.Descendants(System.Xml.Linq.XName.Get("part", "http://www.aiim.org/pdfa/ns/id/")).Single().Value);
    }

    [Fact]
    public void ConformanceSavesKeepTheXmpAttributesNamedXmlns()
    {
        // The prefix c is the one of another namespace in the new packet
        var document = new PdfDocument { PdfAConformance = PdfAConformance.PdfA4 };
        document.Pages.Add(PdfSize.A4);
        document.SetXmpMetadata("<x:xmpmeta xmlns:x='adobe:ns:meta/'><rdf:RDF xmlns:rdf='http://www.w3.org/1999/02/22-rdf-syntax-ns#'><rdf:Description rdf:about='' xmlns:c='urn:other' /><rdf:Description rdf:about='' xmlns:c='urn:custom'><c:Reference c:xmlns='1'>42</c:Reference></rdf:Description></rdf:RDF></x:xmpmeta>"u8.ToArray());

        var read = PdfDocument.Open(document.ToByteArray());

        var xmp = System.Xml.Linq.XDocument.Parse(Encoding.UTF8.GetString(read.GetXmpMetadata()!));
        var reference = xmp.Descendants(System.Xml.Linq.XName.Get("Reference", "urn:custom")).Single();
        Assert.Equal("42", reference.Value);
        Assert.Equal("1", reference.Attribute(System.Xml.Linq.XName.Get("xmlns", "urn:custom"))?.Value);
    }

    [Fact]
    public void TheTrappedEntryIsInTheInformationAndTheXmpMetadata()
    {
        var document = new PdfDocument();
        Assert.Null(document.Information.Trapped);
        document.Information.Trapped = PdfTrapped.True;
        document.UpdateXmpMetadata();

        var read = PdfDocument.Open(document.ToByteArray());
        Assert.Equal(PdfTrapped.True, read.Information.Trapped);
        Assert.Equal("True", read.Information.Dictionary!.GetName(PdfNames.Trapped)!.Value);
        Assert.Contains("<pdf:Trapped>True</pdf:Trapped>", Encoding.UTF8.GetString(read.GetXmpMetadata()!), StringComparison.Ordinal);

        // A packet that has the property keeps it when the information does not have the entry
        read.Information.Trapped = null;
        Assert.Null(read.Information.Trapped);
        read.UpdateXmpMetadata();
        Assert.Contains("<pdf:Trapped>True</pdf:Trapped>", Encoding.UTF8.GetString(read.GetXmpMetadata()!), StringComparison.Ordinal);

        read.Information.Trapped = PdfTrapped.False;
        read.UpdateXmpMetadata();
        Assert.Contains("<pdf:Trapped>False</pdf:Trapped>", Encoding.UTF8.GetString(read.GetXmpMetadata()!), StringComparison.Ordinal);
        Assert.Throws<ArgumentOutOfRangeException>(() => read.Information.Trapped = (PdfTrapped)42);
    }

    [Fact]
    public void XmpMetadataWithPadding()
    {
        var document = new PdfDocument();
        document.Information.Title = "Padded";
        document.UpdateXmpMetadata();
        var length = document.GetXmpMetadata()!.Length;

        #region Pdf_XmpPadding
        // Reserve 2 KB of whitespace in the packet, so that an editor can update it in place
        document.UpdateXmpMetadata(padding: 2048);

        // The packet a PDF/A or PDF/UA save writes
        var options = new PdfSaveOptions { XmpPadding = 2048 };
        #endregion

        var padded = document.GetXmpMetadata()!;
        Assert.HasCount(length + 2048 + 1, padded);
        Assert.EndsWith("\n<?xpacket end=\"w\"?>", Encoding.UTF8.GetString(padded), StringComparison.Ordinal);
        Assert.NotNull(System.Xml.Linq.XDocument.Parse(Encoding.UTF8.GetString(padded)));
        Assert.Throws<ArgumentOutOfRangeException>(() => document.UpdateXmpMetadata(-1));
        Assert.Throws<ArgumentOutOfRangeException>(() => new PdfSaveOptions { XmpPadding = -1 });

        var archived = new PdfDocument { PdfAConformance = PdfAConformance.PdfA2B };
        archived.Information.Title = "Padded";
        archived.Pages.Add(PdfSize.A4);
        var withoutPadding = archived.GetXmpMetadata();
        Assert.Null(withoutPadding);
        var unpadded = PdfDocument.Open(archived.ToByteArray()).GetXmpMetadata()!.Length;
        Assert.HasCount(unpadded + 2048 + 1, PdfDocument.Open(archived.ToByteArray(options)).GetXmpMetadata()!);
    }

    [Fact]
    public void PdfAKeepsTheExistingOutputIntents()
    {
        var document = new PdfDocument { PdfAConformance = PdfAConformance.PdfA2B };
        document.Information.Title = "Printed";
        // The CMYK profile of Imaging is an input profile: PDF/A needs an output profile
        var data = Imaging.Metadata.IccProfile.Cgats001CompatibleCmyk.Data.ToArray();
        var profile = new PdfStream(new PdfDictionary { [PdfNames.N] = PdfInteger.Get(4) });
        profile.SetData(data);
        var profileReference = document.Objects.Add(profile);
        document.Catalog[PdfName.Create("OutputIntents")] = new PdfArray(document.Objects.Add(new PdfDictionary
        {
            [PdfNames.Type] = PdfName.Create("OutputIntent"),
            [PdfNames.S] = PdfName.Create("GTS_PDFX"),
            [PdfName.Create("OutputConditionIdentifier")] = PdfString.FromText("CGATS TR 001"),
            [PdfName.Create("DestOutputProfile")] = profileReference,
        }));
        document.Pages.Add(PdfSize.A4).CreateContentBuilder().SetFillCmyk(0, 1, 1, 0).Rectangle(10, 10, 100, 100).Fill();
        Assert.Contains("needs an output profile of a printer or a monitor", Assert.Throws<InvalidOperationException>(() => document.ToByteArray()).Message, StringComparison.Ordinal);

        "prtr"u8.CopyTo(data.AsSpan(12));
        profile.SetData(data);
        var read = PdfDocument.Open(document.ToByteArray());

        var intents = read.Catalog.Get<PdfArray>(PdfName.Create("OutputIntents"))!.Select(intent => (PdfDictionary)PdfReference.ResolveIfReference(intent)).ToList();
        Assert.Equal(["GTS_PDFX", "GTS_PDFA1"], intents.Select(intent => intent.GetName(PdfNames.S)!.Value));
        var profiles = intents.Select(intent => Assert.IsType<PdfReference>(intent[PdfName.Create("DestOutputProfile")]).ObjectNumber).Distinct();
        Assert.Single(profiles);
        Assert.Equal("CGATS TR 001", intents[1].GetText(PdfName.Create("OutputConditionIdentifier")));

        // DeviceRGB needs an RGB output intent
        document.Pages[0].CreateContentBuilder().SetFillRgb(1, 0, 0).Rectangle(10, 10, 100, 100).Fill();
        Assert.Contains("page 1 uses DeviceRGB", Assert.Throws<InvalidOperationException>(() => document.ToByteArray()).Message, StringComparison.Ordinal);
    }

    [Fact]
    public void PdfANeedsTheSameProfileForEveryOutputIntent()
    {
        var document = new PdfDocument { PdfAConformance = PdfAConformance.PdfA2B };
        document.Pages.Add(PdfSize.A4);
        PdfReference AddIntent(string type, Imaging.Metadata.IccProfile iccProfile)
        {
            var profile = new PdfStream(new PdfDictionary());
            profile.SetData(iccProfile.Data.Span);
            return document.Objects.Add(new PdfDictionary
            {
                [PdfNames.S] = PdfName.Create(type),
                [PdfName.Create("DestOutputProfile")] = document.Objects.Add(profile),
            });
        }

        document.Catalog[PdfName.Create("OutputIntents")] = new PdfArray(AddIntent("GTS_PDFX", Imaging.Metadata.IccProfile.Cgats001CompatibleCmyk), AddIntent("GTS_PDFA1", Imaging.Metadata.IccProfile.Srgb));

        Assert.Contains("the same profile for every output intent", Assert.Throws<InvalidOperationException>(() => document.ToByteArray()).Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("/Cs1 cs", true)]
    [InlineData("/DeviceCMYK CS", true)]
    [InlineData("/Cs1 1 cs", false)] // The operators with other operands are ignored
    [InlineData("[/Cs1] cs", false)]
    [InlineData("/Sh1 sh", true)]
    [InlineData("1 /Sh1 sh", false)]
    [InlineData("0.5 [1] /P1 scn", true)]
    [InlineData("/P1 [1] scn", false)]
    [InlineData("/Im1 Do", true)]
    [InlineData("1 /Im1 Do", false)]
    [InlineData("/F3 [1] 12 Tf", true)]
    [InlineData("1 /F3 12 Tf", false)]
    [InlineData("BI /W 1 /H 1 /BPC 8 /CS /CMYK ID xxxx EI", true)]
    [InlineData("1 BI /W 1 /H 1 /BPC 8 /CS /CMYK ID xxxx EI", false)]
    [InlineData("[0 0 0] 1 k", true)]
    public void PdfAReadsTheOperandsThatNameColorSpaces(string content, bool usesCmyk)
    {
        var document = new PdfDocument { PdfAConformance = PdfAConformance.PdfA2B };
        var page = document.Pages.Add(PdfSize.A4);
        page.CreateContentBuilder().AppendRawContent(Encoding.ASCII.GetBytes(content));
        var cmyk = PdfName.Create("DeviceCMYK");
        var shading = new PdfDictionary { [PdfNames.ColorSpace] = cmyk };
        page.Dictionary[PdfNames.Resources] = new PdfDictionary
        {
            [PdfNames.ColorSpace] = new PdfDictionary { [PdfName.Create("Cs1")] = new PdfArray(PdfName.Create("Pattern"), cmyk) },
            [PdfNames.Shading] = new PdfDictionary { [PdfName.Create("Sh1")] = shading },
            [PdfNames.Pattern] = new PdfDictionary { [PdfName.Create("P1")] = new PdfDictionary { [PdfName.Create("PatternType")] = PdfInteger.Get(2), [PdfNames.Shading] = shading } },
            [PdfNames.XObject] = new PdfDictionary { [PdfName.Create("Im1")] = document.Objects.Add(new PdfStream(new PdfDictionary { [PdfNames.Subtype] = PdfNames.Image, [PdfNames.ColorSpace] = cmyk }, "xxxx"u8)) },
            [PdfNames.Font] = new PdfDictionary
            {
                [PdfName.Create("F3")] = new PdfDictionary
                {
                    [PdfNames.Subtype] = PdfNames.Type3,
                    [PdfNames.CharProcs] = new PdfDictionary { [PdfName.Create("a")] = document.Objects.Add(new PdfStream(new PdfDictionary(), "10 0 d0 0 0 0 1 k"u8)) },
                },
            },
        };

        // The document has other errors: only the color spaces are checked here
        var message = Record.Exception(() => document.ToByteArray())?.Message ?? "";

        Assert.Equal(usesCmyk, message.Contains("page 1 uses DeviceCMYK", StringComparison.Ordinal));
    }

    [Fact]
    public void PdfANeedsAnOutputIntentForTheDeviceColorSpaces()
    {
        var document = new PdfDocument { PdfAConformance = PdfAConformance.PdfA2B };
        var page = document.Pages.Add(PdfSize.A4);
        page.CreateContentBuilder().SetFillRgb(1, 0, 0).SetFillGray(0.5).Rectangle(10, 10, 100, 100).Fill();
        _ = document.ToByteArray();

        // The output intent is sRGB: DeviceCMYK needs a DefaultCMYK color space
        page.CreateContentBuilder().SetStrokeCmyk(0, 0, 0, 1).Rectangle(10, 10, 100, 100).Stroke();
        Assert.Contains("PDF/A-2 allows DeviceCMYK only with an output intent of the same color space or a DefaultCMYK color space (ISO 19005-2, 6.2.4.3): page 1 uses DeviceCMYK", Assert.Throws<InvalidOperationException>(() => document.ToByteArray()).Message, StringComparison.Ordinal);

        var colorSpaces = new PdfDictionary();
        page.Resources![PdfNames.ColorSpace] = colorSpaces;
        colorSpaces[PdfName.Create("DefaultCMYK")] = new PdfArray(PdfName.Create("ICCBased"), PdfNull.Instance);
        _ = document.ToByteArray();

        // The color spaces of the forms are checked too
        var form = document.CreateForm(new PdfRectangle(0, 0, 10, 10));
        form.CreateContentBuilder().SetFillCmyk(0, 0, 0, 1).Rectangle(0, 0, 10, 10).Fill();
        var other = document.Pages.Add(PdfSize.A4);
        other.CreateContentBuilder().DrawForm(form);
        Assert.Contains("page 2 uses DeviceCMYK", Assert.Throws<InvalidOperationException>(() => document.ToByteArray()).Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(PdfAConformance.PdfA2B, "JavaScript", null, "PDF/A-2 does not allow the JavaScript actions: the document (OpenAction) has one")]
    [InlineData(PdfAConformance.PdfA1B, "Launch", null, "PDF/A-1 does not allow the Launch actions: the document (OpenAction) has one")]
    [InlineData(PdfAConformance.PdfA3B, "Named", "Print", "allows the NextPage, PrevPage, FirstPage and LastPage named actions only: the document (OpenAction) has the Print named action")]
    [InlineData(PdfAConformance.PdfA4, "Launch", null, "PDF/A-4 does not allow the Launch actions")]
    [InlineData(PdfAConformance.PdfA4, "JavaScript", null, null)]
    [InlineData(PdfAConformance.PdfA2B, "Named", "NextPage", null)]
    public void PdfAChecksTheActions(PdfAConformance conformance, string type, string? named, string? message)
    {
        var document = new PdfDocument { PdfAConformance = conformance };
        document.Pages.Add(PdfSize.A4);
        var action = new PdfDictionary { [PdfNames.S] = PdfName.Create(type) };
        if (named is not null)
        {
            action[PdfNames.N] = PdfName.Create(named);
        }

        if (type == "JavaScript")
        {
            action[PdfName.Create("JS")] = PdfString.FromText("app.alert('Hello');");
        }

        document.Catalog[PdfName.Create("OpenAction")] = document.Objects.Add(action);

        if (message is null)
        {
            _ = document.ToByteArray();
        }
        else
        {
            Assert.Contains(message, Assert.Throws<InvalidOperationException>(() => document.ToByteArray()).Message, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void PdfAChecksTheActionsOfTheAnnotationsAndThePages()
    {
        var document = new PdfDocument { PdfAConformance = PdfAConformance.PdfA2B };
        var page = document.Pages.Add(PdfSize.A4);
        var link = page.Annotations.AddLink(new PdfRectangle(10, 10, 100, 20), new Uri("https://www.meziantou.net/"));
        _ = document.ToByteArray();

        link.Dictionary[PdfNames.A] = new PdfDictionary
        {
            [PdfNames.S] = PdfName.Create("URI"),
            [PdfName.Create("URI")] = PdfString.FromText("https://www.meziantou.net/"),
            [PdfNames.Next] = new PdfDictionary { [PdfNames.S] = PdfName.Create("Launch") },
        };
        page.Dictionary[PdfName.Create("AA")] = new PdfDictionary { [PdfName.Create("O")] = new PdfDictionary { [PdfNames.S] = PdfName.Create("GoTo"), [PdfName.Create("D")] = new PdfArray(page.Reference, PdfName.Create("Fit")) } };

        var message = Assert.Throws<InvalidOperationException>(() => document.ToByteArray()).Message;
        Assert.Contains("PDF/A-2 does not allow the Launch actions: a Link annotation of page 1 has one", message, StringComparison.Ordinal);
        Assert.Contains("PDF/A-2 does not allow additional actions: page 1 has some (AA)", message, StringComparison.Ordinal);
    }

    [Fact]
    public void PdfAChecksTheActionsAtTheEndOfALongChain()
    {
        var document = new PdfDocument { PdfAConformance = PdfAConformance.PdfA2B };
        document.Pages.Add(PdfSize.A4);
        var action = new PdfDictionary { [PdfNames.S] = PdfName.Create("Launch") };
        for (var i = 0; i < 5000; i++)
        {
            action = new PdfDictionary { [PdfNames.S] = PdfName.Create("Named"), [PdfNames.N] = PdfName.Create("NextPage"), [PdfNames.Next] = document.Objects.Add(action) };
        }

        document.Catalog[PdfName.Create("OpenAction")] = document.Objects.Add(action);

        Assert.Contains("PDF/A-2 does not allow the Launch actions: the document (OpenAction) has one", Assert.Throws<InvalidOperationException>(() => document.ToByteArray()).Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("Templates")]
    [InlineData("Pages")]
    public void PdfAChecksTheActionsOfTheNamedPages(string nameTree)
    {
        // The name tree has 40 levels
        const int Levels = 40;
        var tree = Enumerable.Range(0, Levels).Select(i => string.Create(CultureInfo.InvariantCulture, $"<< /Kids [{i + 9} 0 R] >>"));
        var document = OpenForPdfA(
            catalogEntries: $"/Names << /{nameTree} 8 0 R >>",
            pageEntries: "",
            objects:
            [
                "<< /Type /Template /MediaBox [0 0 100 100] /AA << /O << /S /Named /N /NextPage >> >> /Annots [6 0 R 7 0 R] >>",
                "<< /Type /Annot /Subtype /Link /Rect [0 0 10 10] /F 4 /A << /S /Launch /F (a.exe) >> >>",
                "<< /Type /Annot /Subtype /Link /Rect [0 0 10 10] /F 4 /A << /S /URI /URI (https://example.com/) >> >>",
                .. tree,
                "<< /Names [(Template) 5 0 R] >>",
            ]);
        document.PdfAConformance = PdfAConformance.PdfA2B;
        var message = Assert.Throws<InvalidOperationException>(() => document.ToByteArray()).Message;
        Assert.Contains("PDF/A-2 does not allow the Launch actions: a Link annotation of a template page has one", message, StringComparison.Ordinal);
        Assert.Contains("PDF/A-2 does not allow additional actions: a template page has some (AA)", message, StringComparison.Ordinal);

        var result = document.ConvertToPdfA(PdfAConformance.PdfA2B);

        Assert.True(result.Succeeded, string.Join('\n', result.Violations));
        Assert.Contains("Removed the Launch actions", result.Changes);
        Assert.Contains("Removed the additional actions (AA)", result.Changes);
        var saved = Encoding.Latin1.GetString(document.ToByteArray(new PdfSaveOptions { UseObjectStreams = false, CompressStreams = false }));
        Assert.DoesNotContain("a.exe", saved, StringComparison.Ordinal);
        Assert.Contains("https://example.com/", saved, StringComparison.Ordinal);
    }

    [Fact]
    public void PdfAChecksTheActionsOfTheDeepFieldsAndBookmarks()
    {
        var document = new PdfDocument { PdfAConformance = PdfAConformance.PdfA2B };
        document.Pages.Add(PdfSize.A4);
        var launch = new PdfDictionary { [PdfNames.S] = PdfName.Create("Launch") };
        var item = new PdfDictionary { [PdfNames.Title] = PdfString.FromText("Deep"), [PdfNames.A] = launch };
        var field = new PdfDictionary { [PdfName.Create("T")] = PdfString.FromText("Deep"), [PdfNames.A] = launch.CloneShallow() };
        for (var i = 0; i < 40; i++)
        {
            item = new PdfDictionary { [PdfNames.Title] = PdfString.FromText("Item"), [PdfNames.First] = document.Objects.Add(item) };
            field = new PdfDictionary { [PdfNames.Kids] = new PdfArray(document.Objects.Add(field)) };
        }

        document.Catalog[PdfNames.Outlines] = document.Objects.Add(item);
        document.Catalog[PdfNames.AcroForm] = new PdfDictionary { [PdfName.Create("Fields")] = new PdfArray(document.Objects.Add(field)) };

        var message = Assert.Throws<InvalidOperationException>(() => document.ToByteArray()).Message;
        Assert.Contains("the outline item 'Deep' has one", message, StringComparison.Ordinal);
        Assert.Contains("the form field 'Deep' has one", message, StringComparison.Ordinal);
    }

    [Fact]
    public void PdfAChecksTheAppearancesOfTheAnnotations()
    {
        var document = new PdfDocument { PdfAConformance = PdfAConformance.PdfA2B };
        var page = document.Pages.Add(PdfSize.A4);
        var text = document.Objects.Add(new PdfDictionary
        {
            [PdfNames.Type] = PdfName.Create("Annot"),
            [PdfNames.Subtype] = PdfName.Create("Text"),
            [PdfNames.Rect] = new PdfArray(PdfInteger.Get(10), PdfInteger.Get(10), PdfInteger.Get(30), PdfInteger.Get(30)),
            [PdfNames.Contents] = PdfString.FromText("Note"),
        });
        page.Dictionary[PdfNames.Annots] = new PdfArray(text);

        Assert.Contains("PDF/A-2 needs the appearance of the annotations (AP, ISO 19005-2, 6.3.3): the Text annotation of page 1 has none", Assert.Throws<InvalidOperationException>(() => document.ToByteArray()).Message, StringComparison.Ordinal);

        // PDF/A-1 does not need appearances, but allows the normal one only
        document.PdfAConformance = PdfAConformance.PdfA1B;
        _ = document.ToByteArray();

        var appearance = document.Objects.Add(new PdfStream(new PdfDictionary { [PdfNames.Subtype] = PdfNames.Form, [PdfName.Create("BBox")] = new PdfArray(PdfInteger.Get(0), PdfInteger.Get(0), PdfInteger.Get(20), PdfInteger.Get(20)) }));
        ((PdfDictionary)PdfReference.ResolveIfReference(text)!)[PdfName.Create("AP")] = new PdfDictionary { [PdfNames.N] = appearance, [PdfName.Create("R")] = appearance };
        document.PdfAConformance = PdfAConformance.PdfA2B;
        Assert.Contains("PDF/A-2 allows only the normal appearance of the annotations", Assert.Throws<InvalidOperationException>(() => document.ToByteArray()).Message, StringComparison.Ordinal);

        ((PdfDictionary)PdfReference.ResolveIfReference(text)!)[PdfName.Create("AP")] = new PdfDictionary { [PdfNames.N] = appearance };
        _ = document.ToByteArray();
    }

    [Theory]
    [InlineData(false, false, true)]
    [InlineData(true, false, false)]
    [InlineData(true, true, true)]
    public void ConformanceChecksTheFontsOfTheInteractiveForm(bool hasAppearance, bool needAppearances, bool fails)
    {
        var document = new PdfDocument { PdfUAConformance = PdfUAConformance.PdfUA1, Language = "en" };
        document.Information.Title = "Form";
        document.StructureTree.AddElement("Document");
        var page = document.Pages.Add(PdfSize.A4);
        var helvetica = document.Objects.Add(new PdfDictionary
        {
            [PdfNames.Type] = PdfNames.Font,
            [PdfNames.Subtype] = PdfName.Create("Type1"),
            [PdfNames.BaseFont] = PdfName.Create("Helvetica"),
        });
        var widget = new PdfDictionary
        {
            [PdfNames.Type] = PdfName.Create("Annot"),
            [PdfNames.Subtype] = PdfName.Create("Widget"),
            [PdfName.Create("FT")] = PdfName.Create("Tx"),
            [PdfName.Create("T")] = PdfString.FromText("Name"),
            [PdfName.Create("DA")] = PdfString.FromText("/Helv 12 Tf 0 g"),
            [PdfNames.Rect] = new PdfArray(PdfInteger.Get(10), PdfInteger.Get(10), PdfInteger.Get(200), PdfInteger.Get(30)),
        };
        if (hasAppearance)
        {
            widget[PdfName.Create("AP")] = new PdfDictionary { [PdfNames.N] = document.Objects.Add(new PdfStream(new PdfDictionary { [PdfNames.Subtype] = PdfNames.Form, [PdfName.Create("BBox")] = new PdfArray(PdfInteger.Get(0), PdfInteger.Get(0), PdfInteger.Get(190), PdfInteger.Get(20)) })) };
        }

        var widgetReference = document.Objects.Add(widget);
        page.Dictionary[PdfNames.Annots] = new PdfArray(widgetReference);
        document.Catalog[PdfNames.AcroForm] = new PdfDictionary
        {
            [PdfName.Create("Fields")] = new PdfArray(widgetReference),
            [PdfName.Create("DR")] = new PdfDictionary { [PdfNames.Font] = new PdfDictionary { [PdfName.Create("Helv")] = helvetica } },
            [PdfName.Create("NeedAppearances")] = needAppearances ? PdfBoolean.True : PdfBoolean.False,
        };

        if (fails)
        {
            Assert.Contains("The font 'Helvetica' is not embedded", Assert.Throws<InvalidOperationException>(() => document.ToByteArray()).Message, StringComparison.Ordinal);
        }
        else
        {
            _ = document.ToByteArray();
        }
    }

    [Fact]
    public void PdfARefusesTheNeedAppearancesFlag()
    {
        var document = new PdfDocument { PdfAConformance = PdfAConformance.PdfA2B };
        document.Pages.Add(PdfSize.A4);
        document.Catalog[PdfNames.AcroForm] = new PdfDictionary
        {
            [PdfName.Create("Fields")] = new PdfArray(),
            [PdfName.Create("NeedAppearances")] = PdfBoolean.True,
        };

        Assert.Contains("PDF/A-2 does not allow the NeedAppearances flag", Assert.Throws<InvalidOperationException>(() => document.ToByteArray()).Message, StringComparison.Ordinal);
    }

    [Fact]
    public void ImagesFromImaging()
    {
        using var image = Image.ImportPixelData<Rgba32>([new Rgba32(255, 0, 0, 255), new Rgba32(0, 255, 0, 128), new Rgba32(0, 0, 255, 0), new Rgba32(255, 255, 255, 255)], 2, 2);
        var pdfImage = PdfImage.FromImage(image);
        Assert.True(pdfImage.HasSoftMask);

        var document = new PdfDocument();
        document.Pages.Add(PdfSize.A5).CreateContentBuilder().DrawImage(pdfImage, 10, 10, 100, 100);
        var read = PdfDocument.Open(document.ToByteArray());

        var xobject = read.Pages[0].Resources!.Get<PdfDictionary>(PdfName.Create("XObject"))!.Get<PdfStream>(PdfName.Create("Im1"))!;
        Assert.Equal([255, 0, 0, 0, 255, 0, 0, 0, 255, 255, 255, 255], xobject.GetDecodedData());
        var mask = xobject.Dictionary.Get<PdfStream>(PdfName.Create("SMask"))!;
        Assert.Equal([255, 128, 0, 255], mask.GetDecodedData());
        Assert.Equal("DeviceGray", mask.Dictionary.GetName(PdfName.Create("ColorSpace"))!.Value);
        Assert.Contains("/Im1 Do", Encoding.ASCII.GetString(read.Pages[0].GetContentData()), StringComparison.Ordinal);
    }

    [Fact]
    public void ImagesFromImagingAreNotCopiedBeforeTheirSamples()
    {
        // The samples (3 bytes a pixel) and the alpha (1 byte a pixel) of the image: its 4 bytes a pixel are not copied first
        using var image = new Image<Rgba32>(1000, 1000);
        _ = PdfImage.FromImage(image);

        var before = GC.GetAllocatedBytesForCurrentThread();
        var pdfImage = PdfImage.FromImage(image);
        var allocated = GC.GetAllocatedBytesForCurrentThread() - before;

        Assert.True(pdfImage.HasSoftMask);
        Assert.True(allocated < 4_500_000, $"{allocated} bytes allocated");
    }

    [Fact]
    public void OpaqueImageHasNoSoftMask()
    {
        using var image = Image.ImportPixelData<Rgba32>([new Rgba32(1, 2, 3, 255)], 1, 1);

        Assert.False(PdfImage.FromImage(image).HasSoftMask);

        // PDF samples are integers: floating-point pixels are converted by the caller, never reinterpreted
        using var floats = new Image<RgbaFloat>(1, 1);
        Assert.Throws<ArgumentException>("image", () => PdfImage.FromImage(floats));
    }

    [Fact]
    public void SixteenBitImagesAreBigEndian()
    {
        using var image = Image.ImportPixelData<Gray16>([new Gray16(0x1234)], 1, 1);
        var document = new PdfDocument();
        document.Pages.Add(PdfSize.A5).CreateContentBuilder().DrawImage(PdfImage.FromImage(image), 0, 0, 1, 1);

        var stream = (PdfStream)document.Objects.GetReferences().Select(r => r.Resolve()).Single(o => o is PdfStream s && s.Dictionary.ContainsKey(PdfName.Create("Width")));

        Assert.Equal([0x12, 0x34], stream.GetDecodedData());
        Assert.Equal(16, stream.Dictionary.GetInteger(PdfName.Create("BitsPerComponent")));
    }

    [Fact]
    public void InteropPixelFormatsAreWrittenFromTheirWidening()
    {
        // Another byte order: the samples of Rgba32, with the alpha as soft mask
        using var argb = Image.ImportPixelData<Argb32>([new Argb32(1, 2, 3, 128)], 1, 1);
        Assert.Equal([1, 2, 3], GetImageData(argb, out var bits, out var mask));
        Assert.Equal(8, bits);
        Assert.Equal([128], mask);

        // 5-6-5 bits: the nearest 8-bit samples
        using var bgr565 = Image.ImportPixelData<Bgr565>([new Bgr565(31, 0, 1)], 1, 1);
        Assert.Equal([255, 0, 8], GetImageData(bgr565, out bits, out mask));
        Assert.Equal(8, bits);
        Assert.Null(mask);

        // 10-bit colors: the nearest 16-bit samples, big-endian
        using var rgba1010102 = Image.ImportPixelData<Rgba1010102>([new Rgba1010102(1023, 1, 0, 3)], 1, 1);
        Assert.Equal([0xFF, 0xFF, 0x00, 0x40, 0x00, 0x00], GetImageData(rgba1010102, out bits, out mask));
        Assert.Equal(16, bits);
        Assert.Null(mask);

        static byte[] GetImageData(Image image, out long bitsPerComponent, out byte[]? mask)
        {
            var document = new PdfDocument();
            document.Pages.Add(PdfSize.A5).CreateContentBuilder().DrawImage(PdfImage.FromImage(image), 0, 0, 1, 1);
            var read = PdfDocument.Open(document.ToByteArray());
            var xobject = read.Pages[0].Resources!.Get<PdfDictionary>(PdfName.Create("XObject"))!.Get<PdfStream>(PdfName.Create("Im1"))!;
            bitsPerComponent = xobject.Dictionary.GetInteger(PdfName.Create("BitsPerComponent"));
            mask = xobject.Dictionary.Get<PdfStream>(PdfName.Create("SMask"))?.GetDecodedData();
            return xobject.GetDecodedData();
        }
    }

    [Fact]
    public void CmykImagesAreWrittenAsDeviceCmyk()
    {
        // The ink amounts are the samples of DeviceCMYK (0 is no ink), and a CMYK profile becomes an ICCBased color space
        using var image = Image.ImportPixelData<Cmyk32>([new Cmyk32(1, 2, 3, 4), new Cmyk32(250, 0, 128, 255)], 2, 1);
        var (data, colorSpace, components) = GetImage(PdfImage.FromImage(image));
        Assert.Equal([1, 2, 3, 4, 250, 0, 128, 255], data);
        Assert.Equal("DeviceCMYK", colorSpace);
        Assert.Equal(4, components);

        using var deep = Image.ImportPixelData<Cmyk64>([new Cmyk64(0x0102, 0x0304, 0x0506, 0xFFFF)], 1, 1);
        deep.Metadata.IccProfile = Imaging.Metadata.IccProfile.Cgats001CompatibleCmyk;
        (data, colorSpace, components) = GetImage(PdfImage.FromImage(deep));
        Assert.Equal([0x01, 0x02, 0x03, 0x04, 0x05, 0x06, 0xFF, 0xFF], data);
        Assert.Equal("ICCBased", colorSpace);
        Assert.Equal(4, components);

        // As JPEG: an Adobe CMYK file, whose inverted samples the Decode array restores
        var jpeg = PdfImage.FromImageAsJpeg(deep);
        var document = new PdfDocument();
        document.Pages.Add(PdfSize.A5).CreateContentBuilder().DrawImage(jpeg, 0, 0, 1, 1);
        var read = PdfDocument.Open(document.ToByteArray());
        var xobject = read.Pages[0].Resources!.Get<PdfDictionary>(PdfName.Create("XObject"))!.Get<PdfStream>(PdfName.Create("Im1"))!;
        Assert.Equal("DCTDecode", xobject.Filters.Single().Value);
        Assert.HasCount(8, xobject.Dictionary.Get<PdfArray>(PdfName.Create("Decode"))!);

        static (byte[] Data, string ColorSpace, long Components) GetImage(PdfImage pdfImage)
        {
            var document = new PdfDocument();
            document.Pages.Add(PdfSize.A5).CreateContentBuilder().DrawImage(pdfImage, 0, 0, 1, 1);
            var read = PdfDocument.Open(document.ToByteArray());
            var xobject = read.Pages[0].Resources!.Get<PdfDictionary>(PdfName.Create("XObject"))!.Get<PdfStream>(PdfName.Create("Im1"))!;
            var decodeParameters = xobject.Dictionary.Get<PdfDictionary>(PdfName.Create("DecodeParms"));
            var space = xobject.Dictionary.GetName(PdfName.Create("ColorSpace"))?.Value ?? xobject.Dictionary.Get<PdfArray>(PdfName.Create("ColorSpace"))![0] switch
            {
                PdfName name => name.Value,
                var other => other.ToString()!,
            };
            return (xobject.GetDecodedData(), space, decodeParameters?.GetInteger(PdfName.Create("Colors")) ?? 4);
        }
    }

    [Fact]
    public void ImageIsSharedByThePagesOfADocument()
    {
        using var image = Image.ImportPixelData<Rgb24>([new Rgb24(1, 2, 3)], 1, 1);
        var pdfImage = PdfImage.FromImage(image);
        var document = new PdfDocument();
        document.Pages.Add(PdfSize.A5).CreateContentBuilder().DrawImage(pdfImage, 0, 0, 1, 1).DrawImage(pdfImage, 5, 5, 1, 1);
        document.Pages.Add(PdfSize.A5).CreateContentBuilder().DrawImage(pdfImage, 0, 0, 1, 1);

        var images = document.Objects.GetReferences().Select(r => r.Resolve()).OfType<PdfStream>().Count(s => s.Dictionary.GetName(PdfName.Create("Subtype"))?.Value == "Image");

        Assert.Equal(1, images);
    }

    [Fact]
    public void JpegIsKeptAsItIs()
    {
        using var image = Image.ImportPixelData<Rgb24>(Enumerable.Repeat(new Rgb24(200, 100, 50), 64).ToArray(), 8, 8);
        using var jpeg = new MemoryStream();
        image.Save(jpeg, new Imaging.Formats.JpegEncoder());

        var pdfImage = PdfImage.Load(jpeg.ToArray());
        var document = new PdfDocument();
        document.Pages.Add(PdfSize.A5).CreateContentBuilder().DrawImage(pdfImage, 0, 0, 8, 8);
        var stream = (PdfStream)document.Objects.GetReferences().Select(r => r.Resolve()).Single(o => o is PdfStream s && s.Dictionary.ContainsKey(PdfName.Create("Width")));

        Assert.Equal("DCTDecode", stream.Filters.Single().Value);
        Assert.Equal(jpeg.ToArray(), stream.EncodedData.ToArray());
        Assert.HasCount(8 * 8 * 3, stream.GetDecodedData());
    }

    [Fact]
    public void ImageSamplesUseThePngPredictorsWhenTheyAreSmaller()
    {
        // A gradient: each row differs from the one above by the same bytes, which the Up filter turns into zeros
        using var gradient = Image.ImportPixelData<Rgb24>([.. Enumerable.Range(0, 64 * 64).Select(i => new Rgb24((byte)(i % 64 * 4), (byte)(i / 64 * 4), 128))], 64, 64);
        using var flat = Image.ImportPixelData<Gray8>([.. Enumerable.Repeat(new Gray8(200), 64 * 64)], 64, 64);
        var document = new PdfDocument();
        document.Pages.Add(PdfSize.A5).CreateContentBuilder()
            .DrawImage(PdfImage.FromImage(gradient), 0, 0, 64, 64)
            .DrawImage(PdfImage.FromImage(flat), 100, 0, 64, 64);

        var read = PdfDocument.Open(document.ToByteArray());
        var images = read.Objects.GetReferences().Select(r => r.Resolve()).OfType<PdfStream>().Where(s => s.Dictionary.ContainsKey(PdfNames.Width)).ToArray();
        var predicted = images.Single(s => s.Dictionary.Get<PdfName>(PdfNames.ColorSpace)?.Value == "DeviceRGB");
        var parameters = predicted.Dictionary.Get<PdfDictionary>(PdfNames.DecodeParms);

        Assert.NotNull(parameters);
        Assert.Equal(15, parameters.GetInteger(PdfNames.Predictor));
        Assert.Equal(3, parameters.GetInteger(PdfNames.Colors));
        Assert.Equal(8, parameters.GetInteger(PdfNames.BitsPerComponent));
        Assert.Equal(64, parameters.GetInteger(PdfNames.Columns));
        var expected = new byte[64 * 64 * 3];
        gradient.Frames[0].CopyPixelBytesTo(expected);
        Assert.Equal(expected, predicted.GetDecodedData());

        var plain = images.Single(s => s.Dictionary.Get<PdfName>(PdfNames.ColorSpace)?.Value == "DeviceGray");
        Assert.Equal(Enumerable.Repeat((byte)200, 64 * 64), plain.GetDecodedData());

        // Without compression, the samples are stored as they are
        var uncompressed = PdfDocument.Open(document.ToByteArray(new PdfSaveOptions { CompressStreams = false }));
        var stored = uncompressed.Objects.GetReferences().Select(r => r.Resolve()).OfType<PdfStream>().First(s => s.Dictionary.Get<PdfName>(PdfNames.ColorSpace)?.Value == "DeviceRGB");
        Assert.Empty(stored.Filters);
        Assert.Equal(expected, stored.GetDecodedData());
    }

    [Fact]
    [SuppressMessage("Security", "CA5394:Do not use insecure randomness", Justification = "Generating test inputs, and the fixed seed keeps the cases reproducible.")]
    public void ThePredictorsOfALargeImageAreChosenFromASample()
    {
        // A photo: colors that change slowly, with noise
        const int Width = 1600;
        const int Height = 1200;
        var random = new Random(42);
        var photo = new byte[Width * Height * 3];
        for (var i = 0; i < photo.Length; i++)
        {
            var x = i / 3 % Width;
            var y = i / 3 / Width;
            photo[i] = (byte)(128 + (100 * Math.Sin((x + (i % 3 * 50)) / 200.0) * Math.Cos(y / 150.0)) + random.Next(-3, 4));
        }

        // Rows of a palette of colors that do not follow each other: the differences of the predictors have more values
        var indexes = new byte[Width * Height * 3];
        var palette = new byte[] { 100, 150, 117, 133, 166, 109 };
        for (var i = 0; i < indexes.Length; i++)
        {
            indexes[i] = palette[random.Next(palette.Length)];
        }

        Assert.Equal(PngPredictorCandidates.Png, PngPredictorSelector.Choose(photo, Width * 3, 3).Candidates);
        Assert.Equal(PngPredictorCandidates.Unfiltered, PngPredictorSelector.Choose(indexes, Width * 3, 3).Candidates);

        // A sample does not tell them apart: a flat image, random bytes, a small image, few long rows
        Assert.Equal(PngPredictorCandidates.Both, PngPredictorSelector.Choose(new byte[Width * Height * 3], Width * 3, 3).Candidates);
        Assert.Equal(PngPredictorCandidates.Both, PngPredictorSelector.Choose(RandomNumberGenerator.GetBytes(Width * Height * 3), Width * 3, 3).Candidates);
        Assert.Equal(PngPredictorCandidates.Both, PngPredictorSelector.Choose(photo.AsSpan(0, 60 * 1024 / (Width * 3) * Width * 3), Width * 3, 3).Candidates);
        Assert.Equal(PngPredictorCandidates.Both, PngPredictorSelector.Choose(photo, Width * Height * 3 / 8, 3).Candidates);

        using var image = Image.ImportPixelData<Rgb24>([.. photo.Chunk(3).Select(pixel => new Rgb24(pixel[0], pixel[1], pixel[2]))], Width, Height);
        var document = new PdfDocument();
        document.Pages.Add(PdfSize.A4).CreateContentBuilder().DrawImage(PdfImage.FromImage(image), 0, 0, 100, 100);
        var stream = Assert.Single(PdfDocument.Open(document.ToByteArray()).Pages[0].GetImages()).Dictionary;
        Assert.Equal(15, stream.Get<PdfDictionary>(PdfNames.DecodeParms)?.GetInteger(PdfNames.Predictor));
        Assert.True(photo.AsSpan().SequenceEqual(Assert.Single(PdfDocument.Open(document.ToByteArray()).Pages[0].GetImages()).Stream!.GetDecodedData()));
    }

    [Fact]
    public void TheDetailsOfASmallerImageAreChosenFromASample()
    {
        // The short matches of a noisy photo cost more than the bytes they replace: only the Huffman codes are used
        var noisy = CreatePhoto(400, 300, 3, noise: 2);
        var choice = PngPredictorSelector.Choose(noisy, 400 * 3, 3);
        Assert.Equal(PngPredictorCandidates.Png, choice.Candidates);
        Assert.Equal(ZLibCompressionStrategy.HuffmanOnly, choice.Strategy);
        var written = WriteImage(CreateImage(noisy, 400, 300, 3));
        Assert.True(noisy.AsSpan().SequenceEqual(written.GetDecodedData()));
        Assert.HasCountLessThan(FlateFilter.Encode(Predictor.EncodePng(noisy, 400 * 3, 3)).Length, written.EncodedData.ToArray());

        // A gradient without noise compresses very well after the predictors, whose matches are kept
        var gradient = new byte[400 * 300 * 3];
        for (var i = 0; i < gradient.Length; i++)
        {
            gradient[i] = (byte)((((i / 3 % 400) * (1 + (i % 3))) + (i / 1200)) / 3);
        }

        choice = PngPredictorSelector.Choose(gradient, 400 * 3, 3);
        Assert.Equal((PngPredictorCandidates.Png, ZLibCompressionStrategy.Default), (choice.Candidates, choice.Strategy));
        Assert.True(gradient.AsSpan().SequenceEqual(WriteImage(CreateImage(gradient, 400, 300, 3)).GetDecodedData()));

        // A flat image, and an image of less than 64 KB, are compressed both ways
        Assert.Equal(PngPredictorChoice.Undecided, PngPredictorSelector.Choose(new byte[400 * 300 * 3], 400 * 3, 3));
        Assert.Equal(PngPredictorChoice.Undecided, PngPredictorSelector.Choose(noisy.AsSpan(0, 50 * 400 * 3), 400 * 3, 3));
    }

    [Fact]
    public void TheSameBytesAreCounted()
    {
        for (var length = 0; length <= 70; length++)
        {
            for (var step = 1; step <= 20; step++)
            {
                var left = new byte[length];
                var right = Enumerable.Range(0, length).Select(i => i % step == 0 ? (byte)0 : (byte)(1 + (i % 255))).ToArray();
                Assert.Equal(right.Count(value => value == 0), PngPredictorSelector.CountEqual(left, right));
            }
        }
    }

    [Fact]
    public void TheSamplesOfEveryWidthAreCopied()
    {
        // The pixels are copied by vectors: each width, opaque or with a single pixel that is not
        for (var width = 1; width <= 40; width++)
        {
            for (var transparent = -1; transparent < width; transparent += 3)
            {
                var pixels = new Rgba32[width * 2];
                for (var i = 0; i < pixels.Length; i++)
                {
                    pixels[i] = new Rgba32((byte)(i * 3), (byte)((i * 3) + 1), (byte)((i * 3) + 2), i == width + transparent && transparent >= 0 ? (byte)254 : (byte)255);
                }

                using var image = Image.ImportPixelData<Rgba32>(pixels, width, 2);
                using var bgra = image.CloneAs<Bgra32>();
                foreach (var stream in (PdfStream[])[WriteImage(PdfImage.FromImage(image)), WriteImage(PdfImage.FromImage(bgra))])
                {
                    Assert.Equal(pixels.SelectMany(pixel => (byte[])[pixel.R, pixel.G, pixel.B]), stream.GetDecodedData());
                    Assert.Equal(transparent < 0 ? null : pixels.Select(pixel => pixel.A).ToArray(), stream.Dictionary.Get<PdfStream>(PdfNames.SMask)?.GetDecodedData());
                }
            }
        }
    }

    [Fact]
    public void Example_ImageWithItsPngFile()
    {
        byte[] file;
        using (var photo = CreateImageOfSamples(CreateTextile(400, 300, 3), 400, 300, 3))
        {
            using var png = new MemoryStream();
            photo.Save(png, new PngEncoder { Effort = 8 });
            file = png.ToArray();
        }

        #region Pdf_FromImageWithSource
        // The image is decoded, and the content of its file is given with it
        using var image = Image.Load(file);
        var pdfImage = PdfImage.FromImage(image, file);

        var document = new PdfDocument();
        document.Pages.Add(PdfSize.A4).CreateContentBuilder().DrawImage(pdfImage, 50, 500, 400, 300);

        // The compressed data of the PNG file is stored as it is, unless the library compresses the pixels better
        var data = document.ToByteArray();
        #endregion

        var stream = Assert.Single(PdfDocument.Open(data).Pages[0].GetImages()).Stream!;
        Assert.Equal(GetImageData(file), stream.EncodedData.ToArray());
    }

    [Theory]
    [InlineData(1, 8, 1)]
    [InlineData(1, 16, 7)]
    [InlineData(3, 8, 1)]
    [InlineData(3, 8, 7)]
    [InlineData(3, 16, 1)]
    public void TheDataOfAPngFileIsStoredAsItIs(int colors, int bitsPerComponent, int chunkCount)
    {
        const int Width = 400;
        const int Height = 300;
        var bytesPerPixel = colors * bitsPerComponent / 8;
        var samples = CreateTextile(Width, Height, bytesPerPixel);
        var filtered = Predictor.EncodePng(samples, Width * bytesPerPixel, bytesPerPixel);
        var compressed = Compress(filtered, 9);
        var file = CreatePng(Width, Height, colors, bitsPerComponent, compressed, chunkCount);
        using var image = CreateImageOfSamples(samples, Width, Height, bytesPerPixel, colors);
        var pdfImage = PdfImage.FromImage(image, file);

        var written = WriteImage(pdfImage);
        Assert.Equal(compressed, written.EncodedData.ToArray());
        Assert.True(samples.AsSpan().SequenceEqual(written.GetDecodedData()));

        // The other ways to save the document
        PdfSaveOptions[] options = [new() { Linearize = true }, new() { UseObjectStreams = false }, new() { CompressStreams = false }];
        foreach (var option in options)
        {
            written = WriteImage(pdfImage, option);
            Assert.Equal(option.CompressStreams ? compressed : samples, written.EncodedData.ToArray());
            Assert.True(samples.AsSpan().SequenceEqual(written.GetDecodedData()));
        }
    }

    [Fact]
    public void TheDataOfAPngFileThatIsNotTheImageIsNotUsed()
    {
        const int Width = 400;
        const int Height = 300;
        const int RowLength = Width * 3;
        var samples = CreateTextile(Width, Height, 3);
        var filtered = Predictor.EncodePng(samples, RowLength, 3);
        var compressed = Compress(filtered, 9);
        var image = CreateImage(samples, Width, Height, 3);
        var expected = WriteImage(image).EncodedData.ToArray();
        Assert.NotEqual(expected, compressed);

        // The other header values: the size, the depth, the color type, the methods, the interlacing
        var file = CreatePng(Width, Height, 3, 8, compressed, 1);
        for (var i = 16; i < 29; i++)
        {
            AssertNotUsed(Modify(file, bytes => bytes[i] ^= 1));
        }

        // A sample of the last row, a sample of the first one, a filter that does not exist, a row more, a row less
        AssertNotUsed(CreateFile(Modify(filtered, bytes => bytes[^1]++)));
        AssertNotUsed(CreateFile(Modify(filtered, bytes => bytes[1]++)));
        AssertNotUsed(CreateFile(Modify(filtered, bytes => bytes[RowLength + 1] = 5)));
        AssertNotUsed(CreateFile([.. filtered, .. new byte[RowLength + 1]]));
        AssertNotUsed(CreateFile([.. filtered, 0]));
        AssertNotUsed(CreateFile(filtered[..^(RowLength + 1)]));
        AssertNotUsed(CreateFile(filtered[..^1]));

        // A wrong checksum, a wrong header, truncated data, data after the checksum, and no data at all
        AssertNotUsed(CreatePng(Width, Height, 3, 8, Modify(compressed, bytes => bytes[^1]++), 1));
        AssertNotUsed(CreatePng(Width, Height, 3, 8, Modify(compressed, bytes => bytes[0]++), 1));
        AssertNotUsed(CreatePng(Width, Height, 3, 8, Modify(compressed, bytes => bytes[1] |= 0x20), 1));
        AssertNotUsed(CreatePng(Width, Height, 3, 8, compressed[..^1], 1));
        AssertNotUsed(CreatePng(Width, Height, 3, 8, compressed[..^4], 1));
        AssertNotUsed(CreatePng(Width, Height, 3, 8, compressed[..(compressed.Length / 2)], 3));
        AssertNotUsed(CreatePng(Width, Height, 3, 8, [.. compressed, 1, 2, 3, 4], 2));
        AssertNotUsed(CreatePng(Width, Height, 3, 8, [], 1));
        AssertNotUsed(file[..^(compressed.Length / 2)]);
        AssertNotUsed([]);
        AssertNotUsed(file[..20]);

        // Data that is not well compressed: a low level, another filter, no compression
        AssertNotUsed(CreatePng(Width, Height, 3, 8, Compress(filtered, 1), 1));
        AssertNotUsed(CreatePng(Width, Height, 3, 8, Compress(filtered, 0), 1));
        var unfiltered = new byte[filtered.Length];
        for (var y = 0; y < Height; y++)
        {
            samples.AsSpan(y * RowLength, RowLength).CopyTo(unfiltered.AsSpan((y * (RowLength + 1)) + 1));
        }

        AssertNotUsed(CreateFile(unfiltered));

        byte[] CreateFile(byte[] rows) => CreatePng(Width, Height, 3, 8, Compress(rows, 9), 1);

        void AssertNotUsed(byte[] source)
        {
            using var pixels = CreateImageOfSamples(samples, Width, Height, 3);
            Assert.Equal(expected, WriteImage(PdfImage.FromImage(pixels, source)).EncodedData.ToArray());
        }

        static byte[] Modify(byte[] data, Action<byte[]> modify)
        {
            var copy = data.ToArray();
            modify(copy);
            return copy;
        }
    }

    /// <summary>Creates the samples of a photo: colors that change slowly, with noise.</summary>
    [SuppressMessage("Security", "CA5394:Do not use insecure randomness", Justification = "Generating test inputs, and the fixed seed keeps the cases reproducible.")]
    private static byte[] CreatePhoto(int width, int height, int bytesPerPixel, int noise)
    {
        var random = new Random(42);
        var samples = new byte[width * height * bytesPerPixel];
        for (var i = 0; i < samples.Length; i++)
        {
            var x = i / bytesPerPixel % width;
            var y = i / bytesPerPixel / width;
            samples[i] = (byte)(128 + (100 * Math.Sin((x + (i % bytesPerPixel * 50)) / 50.0) * Math.Cos(y / 40.0)) + random.Next(-noise, noise + 1));
        }

        return samples;
    }

    /// <summary>Creates the samples of a textile: colors that change slowly, with a texture that repeats, whose matches make the data smaller.</summary>
    private static byte[] CreateTextile(int width, int height, int bytesPerPixel)
    {
        var texture = CreatePhoto(37, 11, bytesPerPixel, noise: 20);
        var samples = new byte[width * height * bytesPerPixel];
        for (var i = 0; i < samples.Length; i++)
        {
            var x = i / bytesPerPixel % width;
            var y = i / bytesPerPixel / width;
            samples[i] = (byte)((texture[((((y % 11) * 37) + (x % 37)) * bytesPerPixel) + (i % bytesPerPixel)] / 4) + ((x + y) / 7));
        }

        return samples;
    }

    /// <summary>Creates an image from samples of 8 bits, or of 16 bits (big-endian) for the other numbers of bytes per pixel.</summary>
    private static Image CreateImageOfSamples(byte[] samples, int width, int height, int bytesPerPixel, int colors = 3)
    {
        if (bytesPerPixel == colors)
            return colors == 1 ? Image.ImportPixelBytes<Gray8>(samples, width, height) : Image.ImportPixelBytes<Rgb24>(samples, width, height);

        var values = Enumerable.Range(0, samples.Length / 2).Select(i => (ushort)((samples[i * 2] << 8) | samples[(i * 2) + 1])).ToArray();
        return colors == 1
            ? Image.ImportPixelData<Gray16>([.. values.Select(value => new Gray16(value))], width, height)
            : Image.ImportPixelData<Rgb48>([.. values.Chunk(3).Select(value => new Rgb48(value[0], value[1], value[2]))], width, height);
    }

    private static PdfImage CreateImage(byte[] samples, int width, int height, int bytesPerPixel)
    {
        using var image = CreateImageOfSamples(samples, width, height, bytesPerPixel);
        return PdfImage.FromImage(image);
    }

    /// <summary>Writes a document that draws an image, and reads the image.</summary>
    private static PdfStream WriteImage(PdfImage image, PdfSaveOptions? options = null)
    {
        var document = new PdfDocument();
        document.Pages.Add(PdfSize.A4).CreateContentBuilder().DrawImage(image, 0, 0, 100, 100);
        return Assert.Single(PdfDocument.Open(document.ToByteArray(options)).Pages[0].GetImages()).Stream!;
    }

    private static byte[] Compress(byte[] data, int level)
    {
        using var result = new MemoryStream();
        using (var zlib = new ZLibStream(result, new ZLibCompressionOptions { CompressionLevel = level }, leaveOpen: true))
        {
            zlib.Write(data);
        }

        return result.ToArray();
    }

    /// <summary>Creates a PNG file, whose checksums of the chunks are 0, with its image data cut in chunks.</summary>
    private static byte[] CreatePng(int width, int height, int colors, int bitsPerComponent, byte[] data, int chunkCount)
    {
        List<byte> file = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A];
        AddChunk("IHDR", [.. ToBytes(width), .. ToBytes(height), (byte)bitsPerComponent, colors == 1 ? (byte)0 : (byte)2, 0, 0, 0]);
        AddChunk("tEXt", "Comment\0IDAT"u8);
        for (var i = 0; i < chunkCount; i++)
        {
            AddChunk("IDAT", data.AsSpan((data.Length * i / chunkCount)..(data.Length * (i + 1) / chunkCount)));
        }

        AddChunk("IEND", []);
        return [.. file];

        static byte[] ToBytes(int value) => [(byte)(value >> 24), (byte)(value >> 16), (byte)(value >> 8), (byte)value];

        void AddChunk(string type, ReadOnlySpan<byte> content) => file.AddRange([.. ToBytes(content.Length), .. Encoding.ASCII.GetBytes(type), .. content, 0, 0, 0, 0]);
    }

    /// <summary>Gets the image data of a PNG file: the content of its IDAT chunks.</summary>
    private static byte[] GetImageData(byte[] png)
    {
        var result = new List<byte>();
        for (var position = 8; position < png.Length;)
        {
            var length = (png[position] << 24) | (png[position + 1] << 16) | (png[position + 2] << 8) | png[position + 3];
            if (png.AsSpan(position + 4, 4).SequenceEqual("IDAT"u8))
            {
                result.AddRange(png.AsSpan(position + 8, length));
            }

            position += length + 12;
        }

        return [.. result];
    }

    [Fact]
    public void ImagesCanBeCompressedAsJpeg()
    {
        using var directory = TemporaryDirectory.Create();
        var path = directory / "photo.pdf";
        using (var photo = Image.ImportPixelData<Rgba32>([.. Enumerable.Range(0, 32 * 32).Select(i => new Rgba32((byte)(i % 32 * 8), 100, 50, (byte)(i < 512 ? 255 : 0)))], 32, 32))
        {
            DrawPhotoAsJpeg(photo, path);
        }

        var read = PdfDocument.Open(path);
        var stream = read.Objects.GetReferences().Select(r => r.Resolve()).OfType<PdfStream>().Single(s => s.Dictionary.ContainsKey(PdfNames.SMask));
        var softMask = Assert.IsType<PdfStream>(stream.Dictionary.GetResolved(PdfNames.SMask));

        Assert.Equal("DCTDecode", stream.Filters.Single().Value);
        Assert.Equal(8, stream.Dictionary.GetInteger(PdfNames.BitsPerComponent));
        Assert.Equal(ImageFormat.Jpeg, Image.DetectFormat(stream.EncodedData.Span[..Image.FormatDetectionPrefixLength]));
        var samples = stream.GetDecodedData();
        Assert.HasCount(32 * 32 * 3, samples);
        Assert.InRange(samples[(5 * 32 * 3) + (10 * 3)], 80 - 8, 80 + 8);
        Assert.InRange(samples[(5 * 32 * 3) + (10 * 3) + 1], 100 - 8, 100 + 8);
        Assert.Equal([.. Enumerable.Repeat((byte)255, 512), .. Enumerable.Repeat((byte)0, 512)], softMask.GetDecodedData());
    }

    #region Pdf_FromImageAsJpeg
    private static void DrawPhotoAsJpeg(Image photo, string outputPath)
    {
        // A photo is much smaller as JPEG than as samples compressed without loss; its transparency stays a soft mask
        var image = PdfImage.FromImageAsJpeg(photo, new Imaging.Formats.JpegEncoder { Quality = 85 });

        var document = new PdfDocument();
        document.Pages.Add(new PdfSize(300, 150)).CreateContentBuilder().DrawImage(image, 10, 10, 128, 128);
        document.Save(outputPath);
    }
    #endregion

    [Fact]
    public void ImagesOf16BitsAreRoundedTo8BitsForJpeg()
    {
        using var gray = Image.ImportPixelData<Gray16>([.. Enumerable.Repeat(new Gray16(0x8080), 64)], 8, 8);

        var image = PdfImage.FromImageAsJpeg(gray);
        var document = new PdfDocument();
        document.Pages.Add(PdfSize.A5).CreateContentBuilder().DrawImage(image, 0, 0, 8, 8);
        var stream = (PdfStream)document.Objects.GetReferences().Select(r => r.Resolve()).Single(o => o is PdfStream s && s.Dictionary.ContainsKey(PdfNames.Width));

        Assert.False(image.HasSoftMask);
        Assert.Equal("DeviceGray", stream.Dictionary.Get<PdfName>(PdfNames.ColorSpace)?.Value);
        Assert.All(stream.GetDecodedData(), sample => Assert.InRange(sample, 0x80 - 1, 0x80 + 1));
    }

    [Fact]
    public void Example_AlphaMaskImage()
    {
        #region PdfImage_FromAlphaMask
        // A black band that fades out to the right: only the alpha of its pixels changes
        const int Width = 256;
        const int Height = 32;
        var alpha = new byte[Width * Height];
        for (var i = 0; i < alpha.Length; i++)
        {
            alpha[i] = (byte)(255 - (i % Width));
        }

        var image = PdfImage.FromAlphaMask(alpha, Width, Height, new Rgb24(0, 0, 0));

        var document = new PdfDocument();
        document.Pages.Add(PdfSize.A4).CreateContentBuilder().DrawImage(image, 50, 700, Width, Height);
        var data = document.ToByteArray();
        #endregion

        var xobject = PdfDocument.Open(data).Pages[0].Resources!.Get<PdfDictionary>(PdfName.Create("XObject"))!.Get<PdfStream>(PdfName.Create("Im1"))!;
        Assert.Equal(new byte[Width * Height], xobject.GetDecodedData());
        var palette = Assert.IsType<PdfArray>(xobject.Dictionary.GetResolved(PdfNames.ColorSpace));
        Assert.Equal([0, 0, 0], Assert.IsType<PdfString>(palette[3]).Bytes.ToArray());
        var mask = xobject.Dictionary.Get<PdfStream>(PdfNames.SMask)!;
        Assert.Equal(Width, mask.Dictionary.GetInteger(PdfName.Create("Width")));
        Assert.Equal(Height, mask.Dictionary.GetInteger(PdfName.Create("Height")));
        Assert.Equal(8, mask.Dictionary.GetInteger(PdfName.Create("BitsPerComponent")));
        Assert.Equal(alpha, mask.GetDecodedData());
    }

    [Fact]
    public void AlphaMaskImage_IsRenderedAsTheImageOfItsPixels()
    {
        // Alphas without a pattern, repeated rows and transparent rows
        const int Width = 23;
        const int Height = 17;
        var color = new Rgb24(200, 40, 10);
        var alpha = new byte[Width * Height];
        for (var i = 0; i < alpha.Length; i++)
        {
            alpha[i] = (i / Width) switch { < 5 => (byte)(i * 37), < 9 => (byte)(i % Width * 11), 9 or 10 => 0, _ => (byte)(i * i) };
        }

        using var pixels = Image.ImportPixelData<Rgba32>([.. alpha.Select(a => new Rgba32(color.R, color.G, color.B, a))], Width, Height);
        var image = PdfImage.FromAlphaMask(alpha, Width, Height, color);
        Assert.True(image.HasSoftMask);
        Assert.Equal((Width, Height), (image.Width, image.Height));

        var rendered = Render(image);
        Assert.Equal(Render(PdfImage.FromImage(pixels)), rendered);
        Assert.HasCountGreaterThan(50, rendered.Distinct());

        static Rgba32[] Render(PdfImage image)
        {
            var document = new PdfDocument();
            document.Pages.Add(new PdfSize(60, 50)).CreateContentBuilder().DrawImage(image, 7, 8, 2 * Width, 2 * Height);
            using var page = Rendering.PdfRenderer.RenderPage(PdfDocument.Open(document.ToByteArray()).Pages[0], new Rendering.PdfRenderOptions { Dpi = 72, UseSystemFonts = false });
            var result = new Rgba32[page.Width * page.Height];
            page.Frames[0].CopyPixelDataTo(result);
            return result;
        }
    }

    [Theory]
    [InlineData(PdfAConformance.PdfA2B, true)]
    [InlineData(PdfAConformance.PdfA3B, true)]
    [InlineData(PdfAConformance.PdfA1B, false)]
    public void AlphaMaskImage_InPdfA(PdfAConformance conformance, bool isAllowed)
    {
        var document = new PdfDocument { PdfAConformance = conformance };
        document.Pages.Add(PdfSize.A5).CreateContentBuilder().DrawImage(PdfImage.FromAlphaMask([0, 128, 255, 64], 2, 2, new Rgb24(1, 2, 3)), 0, 0, 20, 20);
        if (isAllowed)
        {
            Assert.Single(PdfDocument.Open(document.ToByteArray()).Pages);
        }
        else
        {
            // The transparency is not part of PDF/A-1
            Assert.Throws<InvalidOperationException>(() => document.ToByteArray());
        }
    }

    [Fact]
    public void AlphaMaskImageArgumentsAreValidated()
    {
        Assert.Throws<ArgumentOutOfRangeException>("width", () => PdfImage.FromAlphaMask([], 0, 1, default));
        Assert.Throws<ArgumentOutOfRangeException>("height", () => PdfImage.FromAlphaMask([0], 1, -1, default));
        Assert.Throws<ArgumentException>("alpha", () => PdfImage.FromAlphaMask([0, 0, 0], 2, 2, default));
        Assert.Throws<ArgumentException>("alpha", () => PdfImage.FromAlphaMask([0], int.MaxValue, int.MaxValue, default));
    }

    [Fact]
    public void Example_BilevelImage()
    {
        #region PdfImage_FromBilevel
        // A 16 x 2 image, one bit per pixel: a set bit is a black pixel
        byte[] pixels = [0b1111_0000, 0b0000_1111, 0b1010_1010, 0b0101_0101];
        var image = PdfImage.FromBilevel(pixels, width: 16, height: 2, PdfBilevelCompression.CcittGroup4);

        var document = new PdfDocument();
        document.Pages.Add(PdfSize.A4).CreateContentBuilder().DrawImage(image, 50, 700, 160, 20);
        var data = document.ToByteArray();
        #endregion

        var xobject = PdfDocument.Open(data).Pages[0].Resources!.Get<PdfDictionary>(PdfName.Create("XObject"))!.Get<PdfStream>(PdfName.Create("Im1"))!;
        Assert.Equal("CCITTFaxDecode", xobject.Filters.Single().Value);
        Assert.Equal([0b0000_1111, 0b1111_0000, 0b0101_0101, 0b1010_1010], xobject.GetDecodedData());
    }

    [SuppressMessage("Security", "CA5394:Do not use insecure randomness", Justification = "Generating test inputs, and the fixed seed keeps the cases reproducible.")]
    [Theory]
    [InlineData(PdfBilevelCompression.CcittGroup4, "CCITTFaxDecode")]
    [InlineData(PdfBilevelCompression.Jbig2, "JBIG2Decode")]
    [InlineData(PdfBilevelCompression.Flate, "FlateDecode")]
    public void BilevelImages(PdfBilevelCompression compression, string filter)
    {
        // 101 pixels per row: the bits after the last pixel of a row are random, they are not pixels
        const int Width = 101;
        const int Height = 37;
        const int Stride = 13;
        var pixels = new byte[Stride * Height];
        new Random(7).NextBytes(pixels);
        for (var y = 10; y < 20; y++)
        {
            // Runs of white and black rows
            pixels.AsSpan(y * Stride, Stride).Fill(y < 15 ? (byte)0 : (byte)0xFF);
        }

        var document = new PdfDocument();
        document.Pages.Add(PdfSize.A5).CreateContentBuilder().DrawImage(PdfImage.FromBilevel(pixels, Width, Height, compression), 0, 0, Width, Height);
        var read = PdfDocument.Open(document.ToByteArray());
        var xobject = read.Pages[0].Resources!.Get<PdfDictionary>(PdfName.Create("XObject"))!.Get<PdfStream>(PdfName.Create("Im1"))!;

        Assert.Equal(filter, xobject.Filters.Single().Value);
        Assert.Equal(1, xobject.Dictionary.GetInteger(PdfName.Create("BitsPerComponent")));
        Assert.Equal("DeviceGray", xobject.Dictionary.GetName(PdfName.Create("ColorSpace"))!.Value);
        var decoded = xobject.GetDecodedData();
        Assert.HasCount(Stride * Height, decoded);
        for (var y = 0; y < Height; y++)
        {
            for (var x = 0; x < Width; x++)
            {
                // DeviceGray: 0 is black
                var black = (pixels[(y * Stride) + (x / 8)] & (0x80 >> (x % 8))) != 0;
                var sample = (decoded[(y * Stride) + (x / 8)] & (0x80 >> (x % 8))) != 0;
                Assert.Equal(black, !sample);
            }
        }
    }

    [Fact]
    public void BilevelImageArgumentsAreValidated()
    {
        Assert.Throws<ArgumentOutOfRangeException>("width", () => PdfImage.FromBilevel([0], 0, 1));
        Assert.Throws<ArgumentOutOfRangeException>("height", () => PdfImage.FromBilevel([0], 1, -1));
        Assert.Throws<ArgumentException>("pixels", () => PdfImage.FromBilevel([0, 0, 0], 9, 2));
        Assert.Throws<ArgumentOutOfRangeException>("width", () => PdfImage.FromBilevel(new byte[131073], 1048577, 1));
        Assert.Throws<ArgumentOutOfRangeException>("compression", () => PdfImage.FromBilevel([0], 1, 1, (PdfBilevelCompression)42));
        Assert.Equal(1048577, PdfImage.FromBilevel(new byte[131073], 1048577, 1, PdfBilevelCompression.Jbig2).Width);
    }

    [Fact]
    public void Example_CreateCard()
    {
        using var directory = TemporaryDirectory.Create();
        var path = directory / "card.pdf";

        CreateCard(path);

        var document = PdfDocument.Open(path);
        Assert.Equal("Welcome", document.Information.Title);
        Assert.Equal(new PdfRectangle(0, 0, 300, 180), document.Pages[0].MediaBox);
        Assert.Equal("Welcome\nYour first PDF document", document.Pages[0].ExtractText());
    }

#pragma warning disable xUnit1013 // An example of the documentation, called by DocumentationImageTests
    #region Pdf_CreateCard
    public static void CreateCard(string outputPath)
    {
        var document = new PdfDocument();
        document.Information.Title = "Welcome";

        // A page of 300 by 180 points (1 point is 1/72 inch); the origin is its lower-left corner
        var page = document.Pages.Add(new PdfSize(300, 180));
        var bold = PdfFont.GetStandardFont(PdfStandardFont.HelveticaBold);
        var regular = PdfFont.GetStandardFont(PdfStandardFont.Helvetica);

        page.CreateContentBuilder()
            .SetFillRgb(0.13, 0.33, 0.62).Rectangle(0, 120, 300, 60).Fill() // a band at the top of the page
            .SetFillGray(1).DrawText("Welcome", bold, 28, 20, 140) // x and y are the start of the baseline
            .SetFillGray(0.2).DrawText("Your first PDF document", regular, 14, 20, 80)
            .SetStrokeRgb(0.13, 0.33, 0.62).SetLineWidth(2).MoveTo(20, 65).LineTo(280, 65).Stroke();

        document.Save(outputPath);
    }
    #endregion
#pragma warning restore xUnit1013

    [Fact]
    public void Example_PageSizes()
    {
        #region Pdf_PageSizes
        var document = new PdfDocument();
        var letter = document.Pages.Add(PdfSize.Letter); // 8.5 x 11 inches: 612 x 792 points
        var landscape = document.Pages.Add(PdfSize.A4.ToLandscape()); // 297 x 210 mm
        var label = document.Pages.Add(PdfSize.FromMillimeters(100, 50));
        var cover = document.Pages.Insert(0, PdfSize.A4); // the new first page

        // The crop box is the region viewers show and print: here, the label without a margin of 18 points (1/4 inch)
        label.CropBox = new PdfRectangle(18, 18, label.MediaBox.Width - 18, label.MediaBox.Height - 18);

        // A page drawn in portrait, shown turned 90 degrees clockwise
        letter.Rotation = 90;

        document.Pages.RemoveAt(document.Pages.IndexOf(cover));
        #endregion

        var read = PdfDocument.Open(document.ToByteArray());
        Assert.Equal(3, read.Pages.Count);
        Assert.Equal(90, read.Pages[0].Rotation);
        Assert.Equal(842, Math.Round(read.Pages[1].MediaBox.Width, MidpointRounding.AwayFromZero));
        Assert.Equal(label.MediaBox.Width - 36, read.Pages[2].CropBox.Width, 5);
        Assert.Equal(landscape.MediaBox.Height, read.Pages[1].MediaBox.Height, 5);
    }

    [Fact]
    public void Example_SaveOptions()
    {
        var document = new PdfDocument();
        document.Pages.Add(PdfSize.A4).CreateContentBuilder().DrawText("Hello", PdfFont.GetStandardFont(PdfStandardFont.Helvetica), 12, 50, 800);

        #region Pdf_SaveOptions
        // The default: compressed streams, object streams and a cross-reference stream (PDF 1.5 and later)
        var compact = document.ToByteArray();

        // A file for older readers: a cross-reference table and a PDF 1.4 header
        var compatible = document.ToByteArray(new PdfSaveOptions { UseObjectStreams = false, Version = PdfVersion.Pdf14 });

        // Content streams left as text, to read them in an editor
        var readable = document.ToByteArray(new PdfSaveOptions { CompressStreams = false });

        // Linearized for fast web view: a viewer shows the first page before the file is downloaded
        var web = document.ToByteArray(new PdfSaveOptions { Linearize = true });
        #endregion

        Assert.Equal("Hello", PdfDocument.Open(compact).Pages[0].ExtractText());
        Assert.StartsWith("%PDF-1.4", Encoding.ASCII.GetString(compatible), StringComparison.Ordinal);
        Assert.Contains("xref", Encoding.ASCII.GetString(compatible), StringComparison.Ordinal);
        Assert.Contains("(Hello) Tj", Encoding.ASCII.GetString(readable), StringComparison.Ordinal);
        Assert.Equal("Hello", PdfDocument.Open(compatible).Pages[0].ExtractText());
        Assert.Contains("/Linearized 1", Encoding.ASCII.GetString(web), StringComparison.Ordinal);
    }

    [Fact]
    public void Example_Metadata()
    {
        #region Pdf_Metadata
        var document = new PdfDocument { Language = "en-US" };
        document.Information.Title = "Quarterly report";
        document.Information.Author = "Finance team";
        document.Information.Subject = "The results of the third quarter";
        document.Information.Keywords = "finance, report";
        document.Information.CreationDate = new DateTimeOffset(2026, 10, 1, 9, 0, 0, TimeSpan.Zero);
        document.Information.SetText("Department", "Finance"); // a custom entry
        document.Pages.Add(PdfSize.A4);

        // PDF 2.0 prefers the XMP metadata: write it from the information above
        document.UpdateXmpMetadata();
        var pdf = document.ToByteArray();

        var read = PdfDocument.Open(pdf);
        var title = read.Information.Title;
        var department = read.Information.GetText("Department");
        var xmp = read.GetXmpMetadata(); // the XMP packet: UTF-8 XML, or null
        #endregion

        Assert.Equal("Quarterly report", title);
        Assert.Equal("Finance", department);
        Assert.Equal("en-US", read.Language);
        Assert.Equal(new DateTimeOffset(2026, 10, 1, 9, 0, 0, TimeSpan.Zero), read.Information.CreationDate);
        Assert.Null(read.Information.Producer);
        Assert.Contains("Quarterly report", Encoding.UTF8.GetString(xmp!), StringComparison.Ordinal);
    }

    [Fact]
    public void Example_OutlineStyles()
    {
        var document = new PdfDocument();
        var page = document.Pages.Add(PdfSize.A4);

        #region Pdf_OutlineStyles
        var summary = document.Outlines.Add("Summary", PdfDestination.FitHorizontally(page, top: 800));
        summary.IsBold = true;
        summary.Color = PdfColor.FromRgb(0.6, 0, 0); // an RGB color
        summary.IsOpen = true; // its children are shown when the document is opened
        summary.Children.Add("Key figures", PdfDestination.Xyz(page, left: 0, top: 600, zoom: 1.5));

        // The outline is a list: items can be inserted, moved and removed
        document.Outlines.Insert(0, new PdfOutlineItem("Cover", PdfDestination.Fit(page)) { IsItalic = true });
        #endregion

        var read = PdfDocument.Open(document.ToByteArray());
        Assert.Equal(["Cover", "Summary"], read.Outlines.Select(item => item.Title));
        Assert.True(read.Outlines[0].IsItalic);
        Assert.True(read.Outlines[1].IsBold);
        Assert.True(read.Outlines[1].IsOpen);
        Assert.Equal(PdfColor.FromRgb(0.6, 0, 0), read.Outlines[1].Color);
        Assert.Equal(1.5, read.Outlines[1].Children[0].Destination!.Zoom);
    }

    [Fact]
    public void Example_ReadLinks()
    {
        var source = new PdfDocument();
        var first = source.Pages.Add(PdfSize.A4);
        var second = source.Pages.Add(PdfSize.A4);
        source.Outlines.Add("Introduction", PdfDestination.Fit(first)).Children.Add("Details", PdfDestination.Fit(second));
        first.Annotations.AddLink(new PdfRectangle(50, 50, 250, 80), PdfDestination.Fit(second));
        first.Annotations.AddLink(new PdfRectangle(50, 100, 250, 130), new Uri("https://www.meziantou.net"));
        var file = source.ToByteArray();

        #region Pdf_ReadLinks
        var document = PdfDocument.Open(file);

        // The outline: a tree of items, each with its title and destination
        var bookmarks = new List<string>();
        foreach (var item in document.Outlines)
        {
            bookmarks.Add(item.Title);
            bookmarks.AddRange(item.Children.Select(child => "  " + child.Title));
        }

        // The links of a page: a web address or a destination in the document
        var targets = new List<string>();
        foreach (var link in document.Pages[0].Annotations.OfType<PdfLinkAnnotation>())
        {
            if (link.Uri is not null)
            {
                targets.Add(link.Uri.AbsoluteUri);
            }
            else if (link.Destination is not null)
            {
                targets.Add("page " + (document.Pages.IndexOf(link.Destination.Page) + 1));
            }
        }
        #endregion

        Assert.Equal(["Introduction", "  Details"], bookmarks);
        Assert.Equal(["page 2", "https://www.meziantou.net/"], targets);
    }

    [Fact]
    public void Example_StampPages()
    {
        using var directory = TemporaryDirectory.Create();
        var input = directory / "card.pdf";
        var output = directory / "approved.pdf";
        CreateCard(input);

        StampPages(input, output);

        var page = PdfDocument.Open(output).Pages[0];
        Assert.Equal("Welcome\nYour first PDF document\nAPPROVED", page.ExtractText());
    }

#pragma warning disable xUnit1013 // An example of the documentation, called by DocumentationImageTests
    #region Pdf_StampPages
    public static void StampPages(string inputPath, string outputPath)
    {
        var document = PdfDocument.Open(inputPath);
        var font = PdfFont.GetStandardFont(PdfStandardFont.HelveticaBold);
        var translucent = new PdfExtGState { FillAlpha = 0.4 };
        var width = font.GetTextWidth("APPROVED", 40);

        foreach (var page in document.Pages)
        {
            // The new content is painted over the content of the page, from the default graphics state
            var box = page.CropBox;
            page.CreateContentBuilder()
                .SetGraphicsState(translucent)
                .SetFillRgb(0.8, 0, 0)
                .Translate(box.Left + (box.Width / 2), box.Bottom + (box.Height / 2)) // the center of the page
                .Rotate(20)
                .DrawText("APPROVED", font, 40, -width / 2, -14);
        }

        document.Save(outputPath);
    }
    #endregion
#pragma warning restore xUnit1013

    [Fact]
    public void Example_SearchText()
    {
        using var directory = TemporaryDirectory.Create();
        var path = directory / "report.pdf";
        var source = new PdfDocument();
        var font = PdfFont.GetStandardFont(PdfStandardFont.Helvetica);
        source.Pages.Add(PdfSize.A4).CreateContentBuilder().DrawText("Introduction", font, 12, 50, 800);
        source.Pages.Add(PdfSize.A4).CreateContentBuilder().DrawText("Revenue grew by 12%", font, 12, 50, 800);
        source.Pages.Add(PdfSize.A4).CreateContentBuilder().DrawText("Revenue by region", font, 12, 50, 800);
        source.Save(path);

        #region Pdf_SearchText
        var document = PdfDocument.Open(path);

        // The numbers of the pages whose text contains a word, whatever its case
        var options = new PdfTextSearchOptions { IgnoreCase = true, WholeWord = true };
        var pages = document.FindText("revenue", options)
            .Select(match => match.PageIndex + 1)
            .Distinct()
            .ToList();
        #endregion

        Assert.Equal([2, 3], pages);
    }

    [Fact]
    public void Example_HighlightText()
    {
        var document = new PdfDocument();
        var font = PdfFont.GetStandardFont(PdfStandardFont.Helvetica);
        document.Pages.Add(PdfSize.A4).CreateContentBuilder()
            .DrawText("The revenue grew by 12% in the", font, 12, 50, 800)
            .DrawText("third quarter of the year.", font, 12, 50, 786);

        #region Pdf_HighlightText
        // Highlights the matches: one rectangle per line of each match
        foreach (var match in document.FindText("the third quarter"))
        {
            match.Page.Annotations.AddTextMarkup(PdfTextMarkupKind.Highlight, match.Bounds);
        }
        #endregion

        var annotation = Assert.Single(document.Pages[0].Annotations);
        Assert.HasCount(2, ((PdfTextMarkupAnnotation)annotation).Regions);
    }

    [Fact]
    public void Example_FindTextWithRegex()
    {
        var document = new PdfDocument();
        var font = PdfFont.GetStandardFont(PdfStandardFont.Helvetica);
        document.Pages.Add(PdfSize.A4).CreateContentBuilder().DrawText("Invoice INV-2024-0042, due 2024-07-01", font, 12, 50, 800);

        #region Pdf_FindTextWithRegex
        var pattern = new Regex(@"INV-(?<year>\d{4})-(?<number>\d+)", RegexOptions.None, TimeSpan.FromSeconds(1));
        var numbers = new List<(string Value, IReadOnlyList<PdfRectangle> Bounds)>();
        foreach (var match in document.FindText(pattern))
        {
            // The value of a group, and its glyphs and boxes
            var group = match.GetGroup("number")!;
            numbers.Add((match.RegexMatch!.Groups["number"].Value, group.Bounds));
        }
        #endregion

        var found = Assert.Single(numbers);
        Assert.Equal("0042", found.Value);
        Assert.Single(found.Bounds);
    }

    [Fact]
    public void Example_FindTextPositions()
    {
        var source = new PdfDocument();
        source.Pages.Add(PdfSize.A4).CreateContentBuilder().DrawText("Revenue grew by 12%", PdfFont.GetStandardFont(PdfStandardFont.Helvetica), 12, 50, 800);
        var file = source.ToByteArray();

        #region Pdf_FindTextPositions
        var document = PdfDocument.Open(file);
        var layout = document.Pages[0].ExtractTextLayout();

        // The boxes of a word, in the coordinates of the page (points, from its bottom left corner)
        var boxes = new List<PdfRectangle>();
        foreach (var line in layout.Lines)
        {
            foreach (var word in line.Words)
            {
                if (word.Text.Equals("grew", StringComparison.OrdinalIgnoreCase))
                {
                    boxes.Add(word.Bounds);
                }
            }
        }
        #endregion

        var box = Assert.Single(boxes);
        Assert.Equal("Revenue grew by 12%", layout.Text);
        Assert.Equal(797.6, box.Bottom, 6);
        Assert.Equal(809.6, box.Top, 6);
        Assert.True(box.Left > 50 && box.Right > box.Left);
    }

    [Fact]
    public void Example_ExtractTextInReadingOrder()
    {
        // A page with two columns whose lines are painted from left to right across the gutter
        var source = new PdfDocument();
        var font = PdfFont.GetStandardFont(PdfStandardFont.Helvetica);
        var builder = source.Pages.Add(PdfSize.A4).CreateContentBuilder();
        builder.DrawText("The first column starts here", font, 10, 50, 800).DrawText("The second column starts here", font, 10, 320, 800);
        builder.DrawText("and goes on below.", font, 10, 50, 788).DrawText("and ends the page.", font, 10, 320, 788);
        var file = source.ToByteArray();

        #region Pdf_ExtractTextInReadingOrder
        var document = PdfDocument.Open(file);
        var options = new PdfTextExtractionOptions { ReadingOrder = PdfTextReadingOrder.Layout };
        var layout = document.Pages[0].ExtractTextLayout(options);

        // The blocks of the page (columns, paragraphs) in reading order, for example to index them separately
        var chunks = new List<string>();
        foreach (var block in layout.Blocks)
        {
            chunks.Add(block.Text);
        }
        #endregion

        Assert.Equal(["The first column starts here\nand goes on below.", "The second column starts here\nand ends the page."], chunks);
        Assert.Equal("The first column starts here The second column starts here\nand goes on below. and ends the page.", document.Pages[0].ExtractText());
    }

    [Fact]
    public void Example_ExpandLigatures()
    {
        // A font whose glyph "fi" is the ligature U+FB01
        var file = new HandWrittenPdf()
            .Add(1, "<< /Type /Catalog /Pages 2 0 R >>")
            .Add(2, "<< /Type /Pages /Kids [3 0 R] /Count 1 >>")
            .Add(3, "<< /Type /Page /Parent 2 0 R /Resources << /Font << /F1 4 0 R >> >> /Contents 5 0 R >>")
            .Add(4, "<< /Type /Font /Subtype /Type1 /BaseFont /Times-Roman /Encoding << /Differences [1 /fi] >> >>")
            .Add(5, HandWrittenPdf.Stream("BT /F1 12 Tf 72 720 Td (\\001nancial) Tj ET"))
            .ToArray();

        #region Pdf_ExpandLigatures
        var document = PdfDocument.Open(file);
        var options = new PdfTextExtractionOptions { ExpandLigatures = true };
        var text = document.Pages[0].ExtractText(options);
        #endregion

        Assert.Equal("financial", text);
        Assert.Equal("ﬁnancial", document.Pages[0].ExtractText());
    }

    [Fact]
    public void Example_InspectFonts()
    {
        var source = new PdfDocument();
        source.Pages.Add(PdfSize.A4).CreateContentBuilder()
            .DrawText("Title", PdfFont.GetStandardFont(PdfStandardFont.HelveticaBold), 20, 50, 800)
            .DrawText("Text", PdfFont.GetStandardFont(PdfStandardFont.TimesRoman), 12, 50, 760);
        source.Pages.Add(PdfSize.A4).CreateContentBuilder().DrawText("Code", PdfFont.GetStandardFont(PdfStandardFont.Courier), 12, 50, 800);
        var file = source.ToByteArray();

        #region Pdf_InspectFonts
        var document = PdfDocument.Open(file);

        // The fonts of the resources of the pages: the /BaseFont of each font dictionary
        var fonts = new SortedSet<string>(StringComparer.Ordinal);
        foreach (var page in document.Pages)
        {
            if (page.Resources?.GetResolved("Font") is not PdfDictionary pageFonts)
                continue;

            foreach (var name in pageFonts.Keys)
            {
                if (pageFonts.GetResolved(name) is PdfDictionary font && font.GetName("BaseFont") is { } baseFont)
                {
                    fonts.Add(baseFont.Value);
                }
            }
        }
        #endregion

        Assert.Equal(["Courier", "Helvetica-Bold", "Times-Roman"], fonts);
    }

    [Fact]
    public async Task Example_DescribeUpload()
    {
        var valid = new PdfDocument();
        valid.Pages.Add(PdfSize.A4);
        valid.Pages.Add(PdfSize.A4);
        var encrypted = new PdfDocument();
        encrypted.Pages.Add(PdfSize.A4);
        encrypted.Encryption = new PdfEncryption("secret", "owner");

        Assert.Equal("2 pages", await DescribeUploadAsync(new MemoryStream(valid.ToByteArray()), XunitCancellationToken));
        Assert.Equal("The document needs a password", await DescribeUploadAsync(new MemoryStream(encrypted.ToByteArray()), XunitCancellationToken));
        Assert.Equal("The file is not a PDF document that can be read", await DescribeUploadAsync(new MemoryStream("Not a PDF file"u8.ToArray()), XunitCancellationToken));
    }

    #region Pdf_DescribeUpload
    public static async Task<string> DescribeUploadAsync(Stream upload, CancellationToken cancellationToken)
    {
        // Lower limits for the files of unknown users: 16 MiB per decoded stream
        var options = new PdfReadOptions { MaxDecodedStreamLength = 16 * 1024 * 1024 };
        try
        {
            var document = await PdfDocument.OpenAsync(upload, options, cancellationToken);
            return $"{document.Pages.Count} pages";
        }
        catch (PdfPasswordException)
        {
            return "The document needs a password";
        }
        catch (PdfResourceLimitException)
        {
            return "The document is too large";
        }
        catch (PdfException)
        {
            // InvalidPdfContentException: not a PDF document, or damaged beyond repair
            // UnsupportedPdfFeatureException: a feature the library does not support
            return "The file is not a PDF document that can be read";
        }
    }
    #endregion

    [Fact]
    public void Example_ChangePassword()
    {
        var source = new PdfDocument();
        source.Pages.Add(PdfSize.A4).CreateContentBuilder().DrawText("Secret", PdfFont.GetStandardFont(PdfStandardFont.Helvetica), 12, 50, 800);
        source.Encryption = new PdfEncryption("user password", "owner password");
        var file = source.ToByteArray();

        #region Pdf_ChangePassword
        // The owner password opens the document with every permission
        var document = PdfDocument.Open(file, new PdfReadOptions { Password = "owner password" });

        // Saved without encryption...
        document.Encryption = null;
        var clear = document.ToByteArray();

        // ...or with new passwords and another algorithm
        document.Encryption = new PdfEncryption("new user password", "new owner password")
        {
            Algorithm = PdfEncryptionAlgorithm.AesWith128BitKey,
        };
        var protectedAgain = document.ToByteArray();
        #endregion

        Assert.True(document.IsEncrypted);
        Assert.False(PdfDocument.Open(clear).IsEncrypted);
        Assert.Equal("Secret", PdfDocument.Open(clear).Pages[0].ExtractText());
        Assert.Throws<PdfPasswordException>(() => PdfDocument.Open(protectedAgain, new PdfReadOptions { Password = "user password" }));
        Assert.Equal("Secret", PdfDocument.Open(protectedAgain, new PdfReadOptions { Password = "new user password" }).Pages[0].ExtractText());
    }

    [Fact]
    public void Example_PdfA3Attachment()
    {
        var fontData = File.ReadAllBytes(TestHarness.RepositoryPaths.Fonts / "noto-sans" / "NotoSans-Regular.subset.ttf");
        var invoiceXml = "<Invoice><Number>2026-001</Number></Invoice>"u8.ToArray();

        #region Pdf_PdfA3Attachment
        var font = PdfFont.Load(fontData);
        var document = new PdfDocument { PdfAConformance = PdfAConformance.PdfA3B };
        document.Information.Title = "Invoice 2026-001";
        document.Pages.Add(PdfSize.A4).CreateContentBuilder().DrawText("Invoice 2026-001", font, 18, 60, 760);

        // PDF/A-3 accepts embedded files of any format, with a MIME type and their relationship to the document
        document.EmbeddedFiles.Add("invoice.xml", invoiceXml, new PdfEmbeddedFileOptions
        {
            Description = "The invoice as structured data",
            MimeType = "application/xml",
            Relationship = PdfAssociatedFileRelationship.Alternative,
            ModificationDate = new DateTimeOffset(2026, 10, 29, 8, 0, 0, TimeSpan.Zero),
        });

        var pdf = document.ToByteArray();
        #endregion

        var read = PdfDocument.Open(pdf);
        var file = Assert.Single(read.EmbeddedFiles);
        Assert.Equal("invoice.xml", file.FileName);
        Assert.Equal(PdfAssociatedFileRelationship.Alternative, file.Relationship);
        Assert.Equal(invoiceXml, file.GetData());
        Assert.Contains("<pdfaid:part>3</pdfaid:part>", Encoding.UTF8.GetString(read.GetXmpMetadata()!), StringComparison.Ordinal);
    }

    [Fact]
    public void Example_AttachElectronicInvoice()
    {
        var fontData = File.ReadAllBytes(TestHarness.RepositoryPaths.Fonts / "noto-sans" / "NotoSans-Regular.subset.ttf");
        var invoiceXml = CreateCrossIndustryInvoice("urn:cen.eu:en16931:2017");

        #region Pdf_AttachElectronicInvoice
        var font = PdfFont.Load(fontData);
        var document = new PdfDocument();
        document.Information.Title = "Invoice 2026-001";
        document.Pages.Add(PdfSize.A4).CreateContentBuilder().DrawText("Invoice 2026-001", font, 18, 60, 760);

        // Embeds factur-x.xml, describes it in the XMP metadata, and saves the document as PDF/A-3b
        document.AttachElectronicInvoice(invoiceXml, PdfElectronicInvoiceProfile.EN16931, new PdfElectronicInvoiceOptions
        {
            Description = "Factur-X invoice",
            ModificationDate = new DateTimeOffset(2026, 10, 29, 8, 0, 0, TimeSpan.Zero),
        });

        var pdf = document.ToByteArray();
        #endregion

        Assert.Equal(PdfAConformance.PdfA3B, document.PdfAConformance);
        var read = PdfDocument.Open(pdf);
        var invoice = read.GetElectronicInvoice();
        Assert.NotNull(invoice);
        Assert.Equal("factur-x.xml", invoice.FileName);
        Assert.Equal("Factur-X invoice", invoice.File.Description);
        Assert.Equal(new DateTimeOffset(2026, 10, 29, 8, 0, 0, TimeSpan.Zero), invoice.File.ModificationDate);
        Assert.Equal(invoiceXml, invoice.GetData());
        var xmp = Encoding.UTF8.GetString(read.GetXmpMetadata()!);
        Assert.Contains("<pdfaid:part>3</pdfaid:part>", xmp, StringComparison.Ordinal);
        Assert.Contains("<fx:ConformanceLevel>EN 16931</fx:ConformanceLevel>", xmp, StringComparison.Ordinal);
        Assert.Contains("<pdfaSchema:namespaceURI>urn:factur-x:pdfa:CrossIndustryDocument:invoice:1p0#</pdfaSchema:namespaceURI>", xmp, StringComparison.Ordinal);
    }

    [Fact]
    public void Example_ReadElectronicInvoice()
    {
        var document = new PdfDocument();
        document.Pages.Add(PdfSize.A4);
        document.AttachElectronicInvoice(CreateCrossIndustryInvoice("urn:factur-x.eu:1p0:minimum"), PdfElectronicInvoiceProfile.Minimum);
        var file = document.ToByteArray();

        #region Pdf_ReadElectronicInvoice
        var read = PdfDocument.Open(file);

        // null when the document carries no invoice. The profile comes from the XMP metadata, or from the XML when the
        // metadata does not describe the invoice
        var invoice = read.GetElectronicInvoice();
        var profile = invoice?.Profile;
        var xml = invoice?.GetData();
        #endregion

        Assert.Equal(PdfElectronicInvoiceProfile.Minimum, profile);
        Assert.Equal(CreateCrossIndustryInvoice("urn:factur-x.eu:1p0:minimum"), xml);
    }

    [Theory]
    [InlineData(PdfElectronicInvoiceProfile.Minimum, "MINIMUM", "factur-x.xml")]
    [InlineData(PdfElectronicInvoiceProfile.BasicWL, "BASIC WL", "factur-x.xml")]
    [InlineData(PdfElectronicInvoiceProfile.Basic, "BASIC", "factur-x.xml")]
    [InlineData(PdfElectronicInvoiceProfile.EN16931, "EN 16931", "factur-x.xml")]
    [InlineData(PdfElectronicInvoiceProfile.Extended, "EXTENDED", "factur-x.xml")]
    [InlineData(PdfElectronicInvoiceProfile.XRechnung, "XRECHNUNG", "xrechnung.xml")]
    public void ElectronicInvoice_RoundTrip(PdfElectronicInvoiceProfile profile, string conformanceLevel, string fileName)
    {
        var xml = CreateCrossIndustryInvoice("urn:cen.eu:en16931:2017");
        var document = new PdfDocument();
        document.Pages.Add(PdfSize.A4);
        document.AttachElectronicInvoice(xml, profile);

        var read = PdfDocument.Open(document.ToByteArray());
        var invoice = read.GetElectronicInvoice();

        Assert.NotNull(invoice);
        Assert.Equal(PdfElectronicInvoiceStandard.FacturX, invoice.Standard);
        Assert.Equal(profile, invoice.Profile);
        Assert.Equal(conformanceLevel, invoice.ConformanceLevel);
        Assert.Equal("1.0", invoice.Version);
        Assert.Equal("INVOICE", invoice.DocumentType);
        Assert.Equal(fileName, invoice.FileName);
        Assert.True(invoice.IsDeclaredInMetadata);
        Assert.Equal(PdfAssociatedFileRelationship.Alternative, invoice.Relationship);
        Assert.Equal("text/xml", invoice.File.MimeType);
        Assert.Equal(xml, invoice.GetData());
        Assert.Equal(invoice.File.Reference, Assert.Single(read.Catalog.Get<PdfArray>(PdfName.Create("AF"))!));
        Assert.Contains("<fx:DocumentFileName>" + fileName + "</fx:DocumentFileName>", Encoding.UTF8.GetString(read.GetXmpMetadata()!), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(PdfAssociatedFileRelationship.Data)]
    [InlineData(PdfAssociatedFileRelationship.Source)]
    public void ElectronicInvoice_Relationship(PdfAssociatedFileRelationship relationship)
    {
        var document = new PdfDocument();
        document.Pages.Add(PdfSize.A4);
        document.AttachElectronicInvoice(new MemoryStream(CreateCrossIndustryInvoice("urn:factur-x.eu:1p0:basicwl")), PdfElectronicInvoiceProfile.BasicWL, new PdfElectronicInvoiceOptions { Relationship = relationship, Version = "1.07" });

        var invoice = PdfDocument.Open(document.ToByteArray()).GetElectronicInvoice();

        Assert.NotNull(invoice);
        Assert.Equal(relationship, invoice.Relationship);
        Assert.Equal("1.07", invoice.Version);
        Assert.Equal(PdfElectronicInvoiceProfile.BasicWL, invoice.Profile);
    }

    [Fact]
    public void ElectronicInvoice_InvalidOptions()
    {
        var document = new PdfDocument();
        var xml = CreateCrossIndustryInvoice("urn:cen.eu:en16931:2017");

        Assert.Throws<ArgumentException>("options", () => document.AttachElectronicInvoice(xml, PdfElectronicInvoiceProfile.EN16931, new PdfElectronicInvoiceOptions { Relationship = PdfAssociatedFileRelationship.Supplement }));
        Assert.Throws<ArgumentException>("options", () => document.AttachElectronicInvoice(xml, PdfElectronicInvoiceProfile.EN16931, new PdfElectronicInvoiceOptions { Version = " " }));
        Assert.Throws<ArgumentOutOfRangeException>("profile", () => document.AttachElectronicInvoice(xml, (PdfElectronicInvoiceProfile)42));
        Assert.Equal(PdfAConformance.None, document.PdfAConformance);
        Assert.Empty(document.EmbeddedFiles);
    }

    [Theory]
    [InlineData(PdfAConformance.None, PdfAConformance.PdfA3B)]
    [InlineData(PdfAConformance.PdfA3B, PdfAConformance.PdfA3B)]
    [InlineData(PdfAConformance.PdfA3U, PdfAConformance.PdfA3U)]
    [InlineData(PdfAConformance.PdfA3A, PdfAConformance.PdfA3A)]
    public void ElectronicInvoice_SetsPdfA3(PdfAConformance conformance, PdfAConformance expected)
    {
        var document = new PdfDocument { PdfAConformance = conformance };

        document.AttachElectronicInvoice(CreateCrossIndustryInvoice("urn:cen.eu:en16931:2017"), PdfElectronicInvoiceProfile.EN16931);

        Assert.Equal(expected, document.PdfAConformance);
    }

    [Theory]
    [InlineData(PdfAConformance.PdfA1B)]
    [InlineData(PdfAConformance.PdfA2B)]
    [InlineData(PdfAConformance.PdfA2U)]
    [InlineData(PdfAConformance.PdfA4)]
    [InlineData(PdfAConformance.PdfA4F)]
    public void ElectronicInvoice_RejectsOtherPdfALevels(PdfAConformance conformance)
    {
        var document = new PdfDocument { PdfAConformance = conformance };

        var exception = Assert.Throws<InvalidOperationException>(() => document.AttachElectronicInvoice(CreateCrossIndustryInvoice("urn:cen.eu:en16931:2017"), PdfElectronicInvoiceProfile.EN16931));

        Assert.Contains("PDF/A-3", exception.Message, StringComparison.Ordinal);
        Assert.Equal(conformance, document.PdfAConformance);
        Assert.Empty(document.EmbeddedFiles);
    }

    [Fact]
    public void ElectronicInvoice_KeepsTheLevelOfAnOpenedPdfADocument()
    {
        var source = new PdfDocument { PdfAConformance = PdfAConformance.PdfA2U };
        source.Pages.Add(PdfSize.A4);
        var document = PdfDocument.Open(source.ToByteArray());
        Assert.Equal(PdfAConformance.None, document.PdfAConformance);

        document.AttachElectronicInvoice(CreateCrossIndustryInvoice("urn:cen.eu:en16931:2017"), PdfElectronicInvoiceProfile.EN16931);

        Assert.Equal(PdfAConformance.PdfA3U, document.PdfAConformance);
        Assert.Contains("<pdfaid:conformance>U</pdfaid:conformance>", Encoding.UTF8.GetString(PdfDocument.Open(document.ToByteArray()).GetXmpMetadata()!), StringComparison.Ordinal);
    }

    [Fact]
    public void ElectronicInvoice_RejectsAnOpenedPdfA4Document()
    {
        var source = new PdfDocument { PdfAConformance = PdfAConformance.PdfA4F };
        source.Pages.Add(PdfSize.A4);
        source.EmbeddedFiles.Add("data.csv", "a,b"u8, new PdfEmbeddedFileOptions { MimeType = "text/csv", Relationship = PdfAssociatedFileRelationship.Data });
        var document = PdfDocument.Open(source.ToByteArray());

        Assert.Throws<InvalidOperationException>(() => document.AttachElectronicInvoice(CreateCrossIndustryInvoice("urn:cen.eu:en16931:2017"), PdfElectronicInvoiceProfile.EN16931));
    }

    [Fact]
    public void ElectronicInvoice_ReplacesTheInvoice()
    {
        var document = new PdfDocument();
        document.Pages.Add(PdfSize.A4);
        document.EmbeddedFiles.Add("data.csv", "a,b"u8, new PdfEmbeddedFileOptions { MimeType = "text/csv", Relationship = PdfAssociatedFileRelationship.Data });
        document.AttachElectronicInvoice(CreateCrossIndustryInvoice("urn:cen.eu:en16931:2017"), PdfElectronicInvoiceProfile.EN16931);
        var read = PdfDocument.Open(document.ToByteArray());

        var xml = CreateCrossIndustryInvoice("urn:cen.eu:en16931:2017#compliant#urn:xeinkauf.de:kosit:xrechnung_3.0");
        read.AttachElectronicInvoice(xml, PdfElectronicInvoiceProfile.XRechnung);
        var result = PdfDocument.Open(read.ToByteArray());

        Assert.Equal(["data.csv", "xrechnung.xml"], result.EmbeddedFiles.Select(file => file.FileName).Order(StringComparer.Ordinal).ToArray());
        Assert.HasCount(2, result.Catalog.Get<PdfArray>(PdfName.Create("AF"))!);
        var invoice = result.GetElectronicInvoice();
        Assert.NotNull(invoice);
        Assert.Equal(PdfElectronicInvoiceProfile.XRechnung, invoice.Profile);
        Assert.Equal(xml, invoice.GetData());
        var xmp = Encoding.UTF8.GetString(result.GetXmpMetadata()!);
        Assert.HasCount(1, xmp.Split("<pdfaSchema:namespaceURI>urn:factur-x:pdfa:CrossIndustryDocument:invoice:1p0#</pdfaSchema:namespaceURI>").Skip(1));
        Assert.HasCount(1, xmp.Split("<fx:ConformanceLevel>").Skip(1));
    }

    [Fact]
    public void ElectronicInvoice_KeepsTheTitleThatOnlyTheXmpMetadataHas()
    {
        var source = new PdfDocument();
        source.Pages.Add(PdfSize.A4);
        source.Information.Title = "Invoice 42";
        source.UpdateXmpMetadata();
        var document = PdfDocument.Open(source.ToByteArray());
        document.Trailer.Remove(PdfNames.Info);

        document.AttachElectronicInvoice(CreateCrossIndustryInvoice("urn:cen.eu:en16931:2017"), PdfElectronicInvoiceProfile.EN16931);

        Assert.Contains(">Invoice 42</rdf:li>", Encoding.UTF8.GetString(document.GetXmpMetadata()!), StringComparison.Ordinal);
        Assert.Equal("Invoice 42", PdfDocument.Open(document.ToByteArray()).Information.Title);
    }

    [Fact]
    public void ElectronicInvoice_WithoutXmpMetadata()
    {
        var document = new PdfDocument();
        document.Pages.Add(PdfSize.A4);
        document.EmbeddedFiles.Add("factur-x.xml", CreateCrossIndustryInvoice("urn:cen.eu:en16931:2017#compliant#urn:factur-x.eu:1p0:basic"), new PdfEmbeddedFileOptions { MimeType = "text/xml", Relationship = PdfAssociatedFileRelationship.Alternative });

        var read = PdfDocument.Open(document.ToByteArray());
        Assert.Null(read.GetXmpMetadata());
        var invoice = read.GetElectronicInvoice();

        Assert.NotNull(invoice);
        Assert.False(invoice.IsDeclaredInMetadata);
        Assert.Equal(PdfElectronicInvoiceStandard.FacturX, invoice.Standard);
        Assert.Equal(PdfElectronicInvoiceProfile.Basic, invoice.Profile);
        Assert.Null(invoice.ConformanceLevel);
        Assert.Null(invoice.Version);
        Assert.Null(invoice.DocumentType);
    }

    [Theory]
    [InlineData("urn:factur-x.eu:1p0:minimum", PdfElectronicInvoiceProfile.Minimum)]
    [InlineData("urn:factur-x.eu:1p0:basicwl", PdfElectronicInvoiceProfile.BasicWL)]
    [InlineData("urn:cen.eu:en16931:2017#compliant#urn:factur-x.eu:1p0:basic", PdfElectronicInvoiceProfile.Basic)]
    [InlineData("urn:cen.eu:en16931:2017", PdfElectronicInvoiceProfile.EN16931)]
    [InlineData("urn:cen.eu:en16931:2017#conformant#urn:factur-x.eu:1p0:extended", PdfElectronicInvoiceProfile.Extended)]
    [InlineData("urn:cen.eu:en16931:2017#compliant#urn:xeinkauf.de:kosit:xrechnung_3.0", PdfElectronicInvoiceProfile.XRechnung)]
    [InlineData("urn:zugferd.de:2p0:minimum", PdfElectronicInvoiceProfile.Minimum)]
    [InlineData("urn:cen.eu:en16931:2017#conformant#urn:zugferd.de:2p0:extended", PdfElectronicInvoiceProfile.Extended)]
    [InlineData("urn:example:unknown", null)]
    public void ElectronicInvoice_ProfileFromTheXml(string guideline, PdfElectronicInvoiceProfile? expected)
    {
        var document = new PdfDocument();
        document.EmbeddedFiles.Add("factur-x.xml", CreateCrossIndustryInvoice(guideline));

        var invoice = PdfDocument.Open(document.ToByteArray()).GetElectronicInvoice();

        Assert.NotNull(invoice);
        Assert.Equal(expected, invoice.Profile);
    }

    [Fact]
    public void ElectronicInvoice_XmlWithADtdIsNotParsed()
    {
        var xml = "<?xml version=\"1.0\"?><!DOCTYPE x [<!ENTITY e \"urn:factur-x.eu:1p0:minimum\">]><x><GuidelineSpecifiedDocumentContextParameter><ID>&e;</ID></GuidelineSpecifiedDocumentContextParameter></x>"u8.ToArray();
        var document = new PdfDocument();
        document.EmbeddedFiles.Add("factur-x.xml", xml);

        var invoice = PdfDocument.Open(document.ToByteArray()).GetElectronicInvoice();

        Assert.NotNull(invoice);
        Assert.Null(invoice.Profile);
        Assert.Equal(xml, invoice.GetData());
    }

    [Fact]
    public void ElectronicInvoice_XRechnungFromTheFileName()
    {
        var document = new PdfDocument();
        document.EmbeddedFiles.Add("XRechnung.xml", "<Invoice/>"u8);

        var invoice = PdfDocument.Open(document.ToByteArray()).GetElectronicInvoice();

        Assert.NotNull(invoice);
        Assert.Equal("XRechnung.xml", invoice.FileName);
        Assert.Equal(PdfElectronicInvoiceProfile.XRechnung, invoice.Profile);
    }

    [Fact]
    public void ElectronicInvoice_None()
    {
        var document = new PdfDocument();
        document.Pages.Add(PdfSize.A4);
        Assert.Null(PdfDocument.Open(document.ToByteArray()).GetElectronicInvoice());

        document.EmbeddedFiles.Add("invoice.xml", "<Invoice/>"u8);
        document.SetXmpMetadata("<x:xmpmeta xmlns:x='adobe:ns:meta/'><rdf:RDF xmlns:rdf='http://www.w3.org/1999/02/22-rdf-syntax-ns#'><rdf:Description rdf:about='' xmlns:fx='urn:factur-x:pdfa:CrossIndustryDocument:invoice:1p0#' fx:DocumentFileName='factur-x.xml' fx:ConformanceLevel='BASIC'/></rdf:RDF></x:xmpmeta>"u8);
        Assert.Null(PdfDocument.Open(document.ToByteArray()).GetElectronicInvoice());
    }

    [Fact]
    public void AnXmpPacketWithDeeplyNestedElementsIsReadAsAnInvalidPacket()
    {
        const int Depth = 100_000;
        var packet = Encoding.UTF8.GetBytes("<x:xmpmeta xmlns:x='adobe:ns:meta/'><rdf:RDF xmlns:rdf='http://www.w3.org/1999/02/22-rdf-syntax-ns#'><rdf:Description rdf:about='' xmlns:fx='urn:factur-x:pdfa:CrossIndustryDocument:invoice:1p0#'>"
            + string.Concat(Enumerable.Repeat("<fx:a>", Depth)) + string.Concat(Enumerable.Repeat("</fx:a>", Depth))
            + "</rdf:Description></rdf:RDF></x:xmpmeta>");
        PdfDocument Create()
        {
            var document = new PdfDocument();
            document.Information.Title = "Title";
            document.Pages.Add(PdfSize.A4);
            document.EmbeddedFiles.Add("factur-x.xml", "<Invoice/>"u8, new PdfEmbeddedFileOptions { MimeType = "text/xml", Relationship = PdfAssociatedFileRelationship.Alternative });
            document.SetXmpMetadata(packet);
            return document;
        }

        // The file name identifies the invoice, as in a document without metadata
        var invoice = Create().GetElectronicInvoice();
        Assert.NotNull(invoice);
        Assert.False(invoice.IsDeclaredInMetadata);

        var updated = Create();
        updated.UpdateXmpMetadata();
        Assert.DoesNotContain("fx:a", Encoding.UTF8.GetString(updated.GetXmpMetadata()!), StringComparison.Ordinal);

        var archived = Create();
        archived.PdfAConformance = PdfAConformance.PdfA3B;
        Assert.DoesNotContain("fx:a", Encoding.UTF8.GetString(PdfDocument.Open(archived.ToByteArray()).GetXmpMetadata()!), StringComparison.Ordinal);

        var attached = Create();
        attached.AttachElectronicInvoice("<Invoice/>"u8, PdfElectronicInvoiceProfile.Basic);
        Assert.Equal(PdfElectronicInvoiceProfile.Basic, attached.GetElectronicInvoice()!.Profile);
    }

    [Fact]
    public void ElectronicInvoice_HandWrittenZugferd10()
    {
        // ZUGFeRD 1.0: the zf schema in the abbreviated form, a file in the name tree only, without /AF
        const string Xml = "<rsm:CrossIndustryDocument xmlns:rsm='urn:ferd:CrossIndustryDocument:invoice:1p0'/>";
        const string Xmp = "<?xpacket begin='' id='W5M0MpCehiHzreSzNTczkc9d'?><x:xmpmeta xmlns:x='adobe:ns:meta/'><rdf:RDF xmlns:rdf='http://www.w3.org/1999/02/22-rdf-syntax-ns#'>"
            + "<rdf:Description rdf:about='' xmlns:zf='urn:ferd:pdfa:CrossIndustryDocument:invoice:1p0#' zf:DocumentType='INVOICE' zf:DocumentFileName='ZUGFeRD-invoice.xml' zf:Version='1.0' zf:ConformanceLevel='BASIC'/>"
            + "</rdf:RDF></x:xmpmeta><?xpacket end='w'?>";
        var file = new HandWrittenPdf()
            .Add(1, "<< /Type /Catalog /Pages 2 0 R /Metadata 4 0 R /Names << /EmbeddedFiles << /Names [(ZUGFeRD-invoice.xml) 5 0 R] >> >> >>")
            .Add(2, "<< /Type /Pages /Kids [3 0 R] /Count 1 >>")
            .Add(3, "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 612 792] >>")
            .Add(4, HandWrittenPdf.Stream(Xmp, " /Type /Metadata /Subtype /XML"))
            .Add(5, "<< /Type /Filespec /F (ZUGFeRD-invoice.xml) /EF << /F 6 0 R >> >>")
            .Add(6, HandWrittenPdf.Stream(Xml, " /Type /EmbeddedFile /Subtype /text#2Fxml"));

        var invoice = PdfDocument.Open(file.ToArray()).GetElectronicInvoice();

        Assert.NotNull(invoice);
        Assert.Equal(PdfElectronicInvoiceStandard.Zugferd10, invoice.Standard);
        Assert.Null(invoice.Profile);
        Assert.Equal("BASIC", invoice.ConformanceLevel);
        Assert.Equal("1.0", invoice.Version);
        Assert.Equal("INVOICE", invoice.DocumentType);
        Assert.Equal("ZUGFeRD-invoice.xml", invoice.FileName);
        Assert.Equal(PdfAssociatedFileRelationship.Unspecified, invoice.Relationship);
        Assert.Equal(Encoding.ASCII.GetBytes(Xml), invoice.GetData());
    }

    [Fact]
    public void ElectronicInvoice_HandWrittenZugferd20()
    {
        // ZUGFeRD 2.0: the properties as elements, a namespace without its final '#', and a file associated with the document only (/AF)
        const string Xmp = "<x:xmpmeta xmlns:x='adobe:ns:meta/'><rdf:RDF xmlns:rdf='http://www.w3.org/1999/02/22-rdf-syntax-ns#'>"
            + "<rdf:Description rdf:about='' xmlns:zf='urn:zugferd:pdfa:CrossIndustryDocument:invoice:2p0'><zf:DocumentFileName> zugferd-invoice.xml </zf:DocumentFileName><zf:ConformanceLevel>en16931</zf:ConformanceLevel></rdf:Description>"
            + "</rdf:RDF></x:xmpmeta>";
        var file = new HandWrittenPdf()
            .Add(1, "<< /Type /Catalog /Pages 2 0 R /Metadata 4 0 R /AF [5 0 R] >>")
            .Add(2, "<< /Type /Pages /Kids [3 0 R] /Count 1 >>")
            .Add(3, "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 612 792] >>")
            .Add(4, HandWrittenPdf.Stream(Xmp, " /Type /Metadata /Subtype /XML"))
            .Add(5, "<< /Type /Filespec /F (zugferd-invoice.xml) /UF (zugferd-invoice.xml) /AFRelationship /Alternative /EF << /F 6 0 R >> >>")
            .Add(6, HandWrittenPdf.Stream("<Invoice/>", " /Type /EmbeddedFile"));

        var invoice = PdfDocument.Open(file.ToArray()).GetElectronicInvoice();

        Assert.NotNull(invoice);
        Assert.Equal(PdfElectronicInvoiceStandard.Zugferd20, invoice.Standard);
        Assert.Equal(PdfElectronicInvoiceProfile.EN16931, invoice.Profile);
        Assert.Equal("en16931", invoice.ConformanceLevel);
        Assert.Null(invoice.Version);
        Assert.Equal(PdfAssociatedFileRelationship.Alternative, invoice.Relationship);
        Assert.Equal("<Invoice/>"u8.ToArray(), invoice.GetData());
    }

    private static byte[] CreateCrossIndustryInvoice(string guideline)
    {
        return Encoding.UTF8.GetBytes(
            "<?xml version=\"1.0\" encoding=\"UTF-8\"?>\n"
            + "<rsm:CrossIndustryInvoice xmlns:rsm=\"urn:un:unece:uncefact:data:standard:CrossIndustryInvoice:100\" xmlns:ram=\"urn:un:unece:uncefact:data:standard:ReusableAggregateBusinessInformationEntity:100\">\n"
            + "  <rsm:ExchangedDocumentContext>\n"
            + "    <ram:GuidelineSpecifiedDocumentContextParameter>\n"
            + "      <ram:ID>" + guideline + "</ram:ID>\n"
            + "    </ram:GuidelineSpecifiedDocumentContextParameter>\n"
            + "  </rsm:ExchangedDocumentContext>\n"
            + "  <rsm:ExchangedDocument>\n"
            + "    <ram:ID>2026-001</ram:ID>\n"
            + "    <ram:TypeCode>380</ram:TypeCode>\n"
            + "  </rsm:ExchangedDocument>\n"
            + "</rsm:CrossIndustryInvoice>\n");
    }

    [Fact]
    public void Example_TaggedLink()
    {
        var fontData = File.ReadAllBytes(TestHarness.RepositoryPaths.Fonts / "noto-sans" / "NotoSans-Regular.subset.ttf");

        #region Pdf_TaggedLink
        var font = PdfFont.Load(fontData);
        var document = new PdfDocument { PdfUAConformance = PdfUAConformance.PdfUA1, Language = "en-US" };
        document.Information.Title = "Contact";
        var page = document.Pages.Add(PdfSize.A4);

        // A type of the application, mapped to the standard type assistive technologies know
        document.StructureTree.MapRole("Lead", "P");
        var root = document.StructureTree.AddElement("Document");
        var lead = root.AddElement("Lead");
        var link = root.AddElement("Link");

        // A link is both content and an annotation: the element holds both
        var annotation = page.Annotations.AddLink(new PdfRectangle(60, 715, 200, 735), new Uri("https://www.meziantou.net"));
        annotation.Contents = "The website of the author";
        link.AddAnnotation(annotation);

        page.CreateContentBuilder()
            .BeginStructureElement(lead).DrawText("Contact the author", font, 14, 60, 760).EndMarkedContent()
            .BeginStructureElement(link).DrawText("www.meziantou.net", font, 12, 60, 720).EndMarkedContent();

        var pdf = document.ToByteArray();
        #endregion

        var read = PdfDocument.Open(pdf);
        Assert.Equal("P", read.StructureTree.RoleMap["Lead"]);
        Assert.Equal(["Lead", "Link"], Assert.Single(read.StructureTree.Elements).Children.Select(child => child.Type));
        Assert.Equal("The website of the author", Assert.Single(read.Pages[0].Annotations).Contents);
    }

    [Fact]
    public void Example_OpenSeekable()
    {
        using var directory = TemporaryDirectory.Create();
        var path = directory.GetFullPath("document.pdf");
        File.WriteAllBytes(path, HandWrittenPdf.CreateSimple("Some text").ToArray());

        #region Pdf_OpenSeekable
        // The objects are read from the stream when they are first used: it stays open while the document is used
        using var stream = File.OpenRead(path);
        var document = PdfDocument.OpenSeekable(stream);
        var text = document.Pages[0].ExtractText();
        #endregion

        Assert.Equal("Some text", text);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task OpenStreamReadsFromItsPosition(bool seekable)
    {
        var file = HandWrittenPdf.CreateSimple().ToArray();
        var content = Encoding.ASCII.GetBytes("prefix").Concat(file).ToArray();

        var sync = new TestStream(content, seekable) { Position = 6 };
        var asynchronous = new TestStream(content, seekable) { Position = 6 };

        Assert.Equal("Hello", PdfDocument.Open(sync).Pages[0].ExtractText());
        Assert.Equal("Hello", (await PdfDocument.OpenAsync(asynchronous)).Pages[0].ExtractText());
        Assert.Equal(content.Length, sync.Offset);
        Assert.Equal(content.Length, asynchronous.Offset);
    }

    [Fact]
    public void OpenStreamCopiesTheBufferOfAMemoryStream()
    {
        var file = HandWrittenPdf.CreateSimple().ToArray();
        var buffer = file.ToArray();
        var stream = new MemoryStream(buffer, 0, buffer.Length, writable: true, publiclyVisible: true);

        var document = PdfDocument.Open(stream);
        Array.Clear(buffer);

        Assert.Equal("Hello", document.Pages[0].ExtractText());
    }

    [Fact]
    public void OpenStreamReadsALargeNonSeekableStreamInChunks()
    {
        var file = HandWrittenPdf.CreateSimple().Add(6, HandWrittenPdf.Stream(new string('x', 3 * 1024 * 1024))).ToArray();

        var document = PdfDocument.Open(new TestStream(file, seekable: false));

        Assert.True(document.Objects.TryGetReference(6, out var reference));
        Assert.HasCount(3 * 1024 * 1024, Assert.IsType<PdfStream>(reference.Resolve()).GetDecodedData());
    }

    [Fact]
    public void OpenSeekableReadsTheObjectsItUses()
    {
        var large = new string('x', 8 * 1024 * 1024);
        var file = HandWrittenPdf.CreateSimple().Add(6, HandWrittenPdf.Stream(large)).ToArray();
        var stream = new TestStream(file, seekable: true);

        var document = PdfDocument.OpenSeekable(stream);
        Assert.Equal("Hello", document.Pages[0].ExtractText());
        Assert.True(document.Objects.TryGetReference(6, out var reference));
        var data = Assert.IsType<PdfStream>(reference.Resolve());

        Assert.InRange(stream.BytesRead, 1, 256 * 1024);
        Assert.Equal(large, Encoding.Latin1.GetString(data.GetDecodedData()));
        Assert.InRange(stream.BytesRead, large.Length, large.Length + (256 * 1024));
    }

    [Fact]
    public void OpenSeekableReadsObjectsLargerThanTheWindow()
    {
        var items = string.Join(' ', Enumerable.Range(0, 50_000).Select(i => i.ToString(System.Globalization.CultureInfo.InvariantCulture)));
        var file = HandWrittenPdf.CreateSimple().Add(6, "[" + items + "]").Add(7, "<< /Length 8 0 R >>\nstream\n" + items + "\nendstream").Add(8, Encoding.ASCII.GetByteCount(items).ToString(System.Globalization.CultureInfo.InvariantCulture)).ToArray();

        var document = PdfDocument.OpenSeekable(new MemoryStream(file));

        Assert.True(document.Objects.TryGetReference(6, out var array));
        Assert.HasCount(50_000, Assert.IsType<PdfArray>(array.Resolve()));
        Assert.True(document.Objects.TryGetReference(7, out var stream));
        Assert.Equal(items, Encoding.ASCII.GetString(Assert.IsType<PdfStream>(stream.Resolve()).GetDecodedData()));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task StreamsNotReadAreCopiedFromTheSeekableStream(bool encrypt)
    {
        var items = string.Join(' ', Enumerable.Range(0, 50_000).Select(i => i.ToString(CultureInfo.InvariantCulture)));
        var file = HandWrittenPdf.CreateSimple().Add(6, HandWrittenPdf.Stream(items)).ToArray();
        var document = PdfDocument.OpenSeekable(new MemoryStream(file));
        Assert.True(document.Objects.TryGetReference(6, out var reference));
        document.Catalog[PdfName.Create("Big")] = reference;
        if (encrypt)
        {
            document.Encryption = new PdfEncryption("user", "owner");
        }

        using var output = new MemoryStream();
        await document.SaveAsync(output);
        var array = document.ToByteArray(new PdfSaveOptions { UseObjectStreams = false });

        // The data is not kept in memory, unless it had to be read to be encrypted
        var stream = Assert.IsType<PdfStream>(reference.Resolve());
        Assert.Equal(encrypt, stream.PendingRange is null);
        foreach (var saved in new[] { output.ToArray(), array })
        {
            var read = PdfDocument.Open(saved, new PdfReadOptions { Password = "user" });
            Assert.Equal("Hello", read.Pages[0].ExtractText());
            var big = Assert.IsType<PdfStream>(read.Catalog.GetResolved(PdfName.Create("Big")));
            Assert.Equal(items, Encoding.ASCII.GetString(big.GetDecodedData()));
        }

        // The asynchronous save keeps the data as a range and hashes it in chunks, the synchronous save copies it: both
        // give the same file identifier (an encrypted document has a random one)
        if (!encrypt)
        {
            using var synchronous = new MemoryStream();
            document.Save(synchronous);
            Assert.Equal(output.ToArray(), synchronous.ToArray());
        }
    }

    [Fact]
    public void OpenSeekableRepairsADamagedFile()
    {
        var file = HandWrittenPdf.CreateSimple().Compress(1, 2, 3, 4);
        file.UseXrefStream = true;
        var text = Encoding.Latin1.GetString(file.ToArray()).Replace("startxref", "startxreX", StringComparison.Ordinal);

        var document = PdfDocument.OpenSeekable(new MemoryStream(Encoding.Latin1.GetBytes(text)));

        Assert.True(document.IsRepaired);
        Assert.Equal("Hello", document.Pages[0].ExtractText());
    }

    [Fact]
    public void OpenSeekableReadsEncryptedDocuments()
    {
        var document = new PdfDocument();
        document.Pages.Add(PdfSize.A4).CreateContentBuilder().DrawText("Text", PdfFont.GetStandardFont(PdfStandardFont.Helvetica), 24, 60, 700);
        document.Information.Title = "Title";
        document.Encryption = new PdfEncryption("user", "owner");
        var file = document.ToByteArray(new PdfSaveOptions { UseObjectStreams = false });

        var read = PdfDocument.OpenSeekable(new MemoryStream(file), new PdfReadOptions { Password = "user" });

        Assert.Equal("Title", read.Information.Title);
        Assert.Equal("Text", read.Pages[0].ExtractText());
    }

    [Fact]
    public void OpenSeekableDocumentIsSavedIncrementally()
    {
        var file = HandWrittenPdf.CreateSimple().ToArray();
        var document = PdfDocument.OpenSeekable(new MemoryStream(file));
        document.Information.Title = "Updated";

        using var output = new MemoryStream();
        document.SaveIncremental(output);

        Assert.Equal(file, output.ToArray().AsSpan(0, file.Length).ToArray());
        var read = PdfDocument.Open(output.ToArray());
        Assert.Equal("Updated", read.Information.Title);
        Assert.Equal("Hello", read.Pages[0].ExtractText());
        Assert.Equal("Hello", PdfDocument.Open(document.ToByteArray()).Pages[0].ExtractText());
    }

    [Fact]
    public void OpenSeekableRequiresASeekableStream()
    {
        Assert.Throws<ArgumentException>(() => PdfDocument.OpenSeekable(new TestStream([], seekable: false)));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void OpenSeekableReadsFilesLargerThan2GB(bool repair)
    {
        // A file of 3 GB whose objects are after 2.5 GB, and NUL bytes (whitespace) before them: the stream generates it
        const long Start = 2_500_000_000L;
        var header = Encoding.ASCII.GetBytes("%PDF-1.7\n");
        var body = new StringBuilder();
        var offsets = new List<long>();
        foreach (var obj in new[]
        {
            "<< /Type /Catalog /Pages 2 0 R >>",
            "<< /Type /Pages /Kids [3 0 R] /Count 1 >>",
            "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 612 792] /Resources << /Font << /F1 4 0 R >> >> /Contents 5 0 R >>",
            "<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica >>",
            HandWrittenPdf.Stream("BT /F1 12 Tf 72 720 Td (Far away) Tj ET"),
        })
        {
            offsets.Add(Start + body.Length);
            body.Append(System.Globalization.CultureInfo.InvariantCulture, $"{offsets.Count} 0 obj\n{obj}\nendobj\n");
        }

        var xref = Start + body.Length;
        if (!repair)
        {
            body.Append("xref\n0 6\n0000000000 65535 f \n");
            foreach (var offset in offsets)
            {
                body.Append(System.Globalization.CultureInfo.InvariantCulture, $"{offset:D10} 00000 n \n");
            }

            body.Append(System.Globalization.CultureInfo.InvariantCulture, $"trailer\n<< /Size 6 /Root 1 0 R >>\nstartxref\n{xref}\n%%EOF\n");
        }

        var stream = new TestStream([(0, header), (Start, Encoding.ASCII.GetBytes(body.ToString()))], Start + body.Length);

        var document = PdfDocument.OpenSeekable(stream);

        Assert.Equal(repair, document.IsRepaired);
        Assert.Equal("Far away", document.Pages[0].ExtractText());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task FilesLargerThan2GBAreSavedWithoutLoadingTheirStreams(bool useObjectStreams)
    {
        // Two streams of 1.2 GB: their data is zeros between markers, which the sparse streams do not store
        const int PaddingLength = 1_200_000_000;
        var segments = new List<(long Offset, byte[] Data)>();
        var position = 0L;
        var offsets = new List<long>();
        void Append(string text)
        {
            var bytes = Encoding.ASCII.GetBytes(text);
            segments.Add((position, bytes));
            position += bytes.Length;
        }

        void AppendObject(string value)
        {
            offsets.Add(position);
            Append(string.Create(CultureInfo.InvariantCulture, $"{offsets.Count} 0 obj\n{value}\nendobj\n"));
        }

        Append("%PDF-1.7\n");
        AppendObject("<< /Type /Catalog /Pages 2 0 R /Padding [6 0 R 7 0 R] >>");
        AppendObject("<< /Type /Pages /Kids [3 0 R] /Count 1 >>");
        AppendObject("<< /Type /Page /Parent 2 0 R /MediaBox [0 0 612 792] /Resources << /Font << /F1 4 0 R >> >> /Contents 5 0 R >>");
        AppendObject("<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica >>");
        AppendObject(HandWrittenPdf.Stream("BT /F1 12 Tf 72 720 Td (Far away) Tj ET"));
        for (var i = 6; i <= 7; i++)
        {
            offsets.Add(position);
            Append(string.Create(CultureInfo.InvariantCulture, $"{i} 0 obj\n<< /Length {PaddingLength} >>\nstream\nBEGIN{i}"));
            position += PaddingLength - "BEGIN6".Length - "END6".Length;
            Append(string.Create(CultureInfo.InvariantCulture, $"END{i}\nendstream\nendobj\n"));
        }

        var xref = position;
        var table = new StringBuilder("xref\n0 8\n0000000000 65535 f \n");
        foreach (var offset in offsets)
        {
            table.Append(CultureInfo.InvariantCulture, $"{offset:D10} 00000 n \n");
        }

        Append(table.Append(CultureInfo.InvariantCulture, $"trailer\n<< /Size 8 /Root 1 0 R >>\nstartxref\n{xref}\n%%EOF\n").ToString());
        var source = new TestStream([.. segments], position);

        // The data of the streams is copied from the source in chunks: the save does not allocate their size
        var document = PdfDocument.OpenSeekable(source);
        using var saved = new SparseStream();
        var allocated = GC.GetAllocatedBytesForCurrentThread();
        document.Save(saved, new PdfSaveOptions { UseObjectStreams = useObjectStreams });
        Assert.True(GC.GetAllocatedBytesForCurrentThread() - allocated < 64 * 1024 * 1024);
        Assert.True(saved.Length > 2L * PaddingLength);

        saved.Position = 0;
        var read = PdfDocument.OpenSeekable(saved);
        Assert.False(read.IsRepaired);
        Assert.True(read.Reader!.LastXrefOffset > int.MaxValue);
        Assert.Equal("Far away", read.Pages[0].ExtractText());
        AssertPadding(read, 0, "BEGIN6", "END6");
        AssertPadding(read, 1, "BEGIN7", "END7");

        // The incremental update of the saved file: the original file is kept as a range of the input, not in memory
        read.Information.Title = "Updated";
        using var updated = new SparseStream();
        allocated = GC.GetAllocatedBytesForCurrentThread();
        var thread = Environment.CurrentManagedThreadId;
        await read.SaveIncrementalAsync(updated);
        Assert.Equal(thread, Environment.CurrentManagedThreadId);
        Assert.True(GC.GetAllocatedBytesForCurrentThread() - allocated < 64 * 1024 * 1024);
        Assert.True(updated.Length > saved.Length);

        updated.Position = 0;
        var reread = PdfDocument.OpenSeekable(updated);
        Assert.Equal("Updated", reread.Information.Title);
        var tail = new byte[1024];
        updated.Position = updated.Length - tail.Length;
        updated.ReadExactly(tail);
        Assert.Contains(string.Create(CultureInfo.InvariantCulture, $"/Prev {read.Reader.LastXrefOffset}"), Encoding.ASCII.GetString(tail));
        Assert.True(reread.Reader!.LastXrefOffset > saved.Length);
        Assert.Equal("Far away", reread.Pages[0].ExtractText());
        AssertPadding(reread, 1, "BEGIN7", "END7");

        static void AssertPadding(PdfDocument document, int index, string start, string end)
        {
            var stream = Assert.IsType<PdfStream>(Assert.IsType<PdfArray>(document.Catalog.GetResolved(PdfName.Create("Padding"))).GetResolved(index));
            var range = stream.PendingRange!;
            Assert.Equal(PaddingLength, range.Length);
            var bytes = new byte[start.Length];
            range.Input.Read(range.Offset, bytes);
            Assert.Equal(start, Encoding.ASCII.GetString(bytes));
            bytes = new byte[end.Length];
            range.Input.Read(range.Offset + range.Length - end.Length, bytes);
            Assert.Equal(end, Encoding.ASCII.GetString(bytes));
        }
    }

    [Fact]
    public void RecoveryScanOfAStreamFindsWhatTheScanOfMemoryFinds()
    {
        // The stream is scanned in chunks of 4 MiB: objects and trailers are placed around the end of the first chunk
        var file = new StringBuilder("%PDF-1.7\n");
        file.Append('%', (4 * 1024 * 1024) - 300).Append('\n');
        for (var i = 0; i < 40; i++)
        {
            file.Append(System.Globalization.CultureInfo.InvariantCulture, $"{i + 1} 0 obj\n(x)\nendobj\n");
            if (i % 5 == 0)
            {
                file.Append("trailer\n<< /Root 1 0 R >>\n");
            }
        }

        for (var shift = 0; shift < 12; shift++)
        {
            var bytes = Encoding.Latin1.GetBytes(new string(' ', shift) + file);
            var memory = Parsing.PdfRecoveryScanner.Scan(new Parsing.MemoryPdfInput(bytes), maxDepth: 64);
            var stream = Parsing.PdfRecoveryScanner.Scan(new Parsing.StreamPdfInput(new MemoryStream(bytes)), maxDepth: 64);

            Assert.HasCount(40, memory.Offsets);
            Assert.Equal(memory.Offsets.OrderBy(o => o.Key), stream.Offsets.OrderBy(o => o.Key));
            Assert.Equal(memory.TrailerOffsets, stream.TrailerOffsets);
        }
    }

    [Fact]
    public void ReadingADocumentDoesNotChangeItsObjects()
    {
        var file = HandWrittenPdf.CreateSimple().Add(6, "<< /Title (T) /Nested << /Array [1 [2 3] << /A 1 >>] >> >>").ToArray();
        var document = PdfDocument.Open(file);
        document.Pages[0].ExtractText();
        foreach (var reference in document.Objects.GetReferences())
        {
            reference.Resolve();
        }

        using var output = new MemoryStream();
        document.SaveIncremental(output);

        var update = Encoding.Latin1.GetString(output.ToArray()[file.Length..]);
        Assert.DoesNotContain(" obj", update, StringComparison.Ordinal);
    }

    [Fact]
    public void IncrementalSaveWritesTheObjectsWhoseNestedObjectsChanged()
    {
        var file = HandWrittenPdf.CreateSimple().Add(6, "<< /Nested << /Array [1 [2 3]] >> >>").Add(7, "(Seven)").Add(8, HandWrittenPdf.Stream("q Q")).ToArray();
        var document = PdfDocument.Open(file);
        var objects = document.Objects;
        Assert.True(objects.TryGetReference(6, out var nested));
        Assert.True(objects.TryGetReference(7, out var replaced));
        Assert.True(objects.TryGetReference(8, out var stream));
        Assert.True(objects.TryGetReference(4, out var font));
        font.Resolve();

        var array = Assert.IsType<PdfArray>(Assert.IsType<PdfDictionary>(nested.Resolve()).Get<PdfDictionary>(PdfName.Create("Nested"))!.Get<PdfArray>(PdfName.Create("Array"))!);
        Assert.IsType<PdfArray>(array[1]).Add(PdfInteger.Get(4));
        objects.Set(replaced, PdfString.FromText("Replaced"));
        Assert.IsType<PdfStream>(stream.Resolve()).SetData("Q q"u8);

        using var output = new MemoryStream();
        document.SaveIncremental(output);

        var update = Encoding.Latin1.GetString(output.ToArray()[file.Length..]);
        Assert.Contains("6 0 obj", update, StringComparison.Ordinal);
        Assert.Contains("7 0 obj", update, StringComparison.Ordinal);
        Assert.Contains("8 0 obj", update, StringComparison.Ordinal);
        Assert.DoesNotContain("4 0 obj", update, StringComparison.Ordinal);
        var read = PdfDocument.Open(output.ToArray());
        Assert.True(read.Objects.TryGetReference(6, out var readNested));
        Assert.HasCount(3, Assert.IsType<PdfArray>(Assert.IsType<PdfDictionary>(readNested.Resolve()).Get<PdfDictionary>(PdfName.Create("Nested"))!.Get<PdfArray>(PdfName.Create("Array"))![1]));
    }

    [Fact]
    public void Example_UnencryptedWrapper()
    {
        var secret = new PdfDocument();
        secret.Pages.Add(PdfSize.A4).CreateContentBuilder().DrawText("Secret", PdfFont.GetStandardFont(PdfStandardFont.Helvetica), 24, 60, 700);
        secret.Encryption = new PdfEncryption("password", "owner");
        var encryptedPdf = secret.ToByteArray();

        #region Pdf_UnencryptedWrapper
        // The wrapper is not encrypted: its pages tell a reader without the cryptographic filter how to open the payload
        var wrapper = new PdfDocument();
        wrapper.Pages.Add(PdfSize.A4).CreateContentBuilder()
            .DrawText("This document is encrypted: open it with a PDF 2.0 reader", PdfFont.GetStandardFont(PdfStandardFont.Helvetica), 12, 60, 700);
        wrapper.SetEncryptedPayload("document.pdf", encryptedPdf, cryptographicFilter: "Standard");
        var file = wrapper.ToByteArray();

        // A reader finds the payload, and opens it with its password
        var payload = PdfDocument.Open(file).EncryptedPayload;
        var document = payload?.OpenDocument(new PdfReadOptions { Password = "password" });
        #endregion

        Assert.NotNull(payload);
        Assert.Equal("Standard", payload.CryptographicFilter);
        Assert.Null(payload.Version);
        Assert.Equal("Secret", document!.Pages[0].ExtractText());
        var read = PdfDocument.Open(file);
        Assert.False(read.IsEncrypted);
        Assert.Equal(PdfVersion.Pdf20, read.Version);
        Assert.Throws<InvalidOperationException>(() => read.SetEncryptedPayload("other.pdf", encryptedPdf, "Standard"));
    }

    [Fact]
    public void HandWrittenUnencryptedWrapperIsRead()
    {
        // ISO 32000-2, 7.6.7: the payload named by the collection, among other embedded files
        var payload = Encoding.Latin1.GetString(HandWrittenPdf.CreateSimple("Payload").ToArray());
        var file = new HandWrittenPdf()
            .Add(1, "<< /Type /Catalog /Pages 2 0 R /Collection << /Type /Collection /D (payload.pdf) /View /H >> /AF [5 0 R] /Names << /EmbeddedFiles << /Names [(notes.txt) 7 0 R (payload.pdf) 5 0 R] >> >> >>")
            .Add(2, "<< /Type /Pages /Kids [] /Count 0 >>")
            .Add(5, "<< /Type /Filespec /F (payload.pdf) /UF (payload.pdf) /AFRelationship /EncryptedPayload /EP << /Type /EncryptedPayload /Subtype /ExampleFilter /Version /1.2 >> /EF << /F 6 0 R >> >>")
            .Add(6, HandWrittenPdf.Stream(payload, " /Type /EmbeddedFile /Subtype /application#2Fpdf"))
            .Add(7, "<< /Type /Filespec /F (notes.txt) /EF << /F 8 0 R >> >>")
            .Add(8, HandWrittenPdf.Stream("Notes", " /Type /EmbeddedFile"));
        file.Header = "%PDF-2.0\n";

        var document = PdfDocument.Open(file.ToArray());
        var encrypted = document.EncryptedPayload;

        Assert.NotNull(encrypted);
        Assert.Equal("payload.pdf", encrypted.File.FileName);
        Assert.Equal("ExampleFilter", encrypted.CryptographicFilter);
        Assert.Equal("1.2", encrypted.Version);
        Assert.Equal("Payload", encrypted.OpenDocument().Pages[0].ExtractText());
        Assert.Null(PdfDocument.Open(HandWrittenPdf.CreateSimple().ToArray()).EncryptedPayload);
    }

    [Fact]
    public void EncryptedPayloadIsDecodedWithTheLimitsOfTheWrapper()
    {
        var wrapper = new PdfDocument();
        wrapper.SetEncryptedPayload("document.pdf", new byte[100_000], "Standard");
        var file = wrapper.ToByteArray();

        var payload = PdfDocument.Open(file, new PdfReadOptions { MaxDecodedStreamLength = 1000 }).EncryptedPayload;

        Assert.NotNull(payload);
        Assert.Throws<PdfResourceLimitException>(payload.GetData);
    }

    /// <summary>A stream over bytes, or over segments of a sparse file of NUL bytes, that counts what is read.</summary>
    /// <summary>A readable and writable stream that does not store the pages of zeros, for files larger than the memory.</summary>
    private sealed class SparseStream : Stream
    {
        private const int PageSize = 1024 * 1024;
        private readonly Dictionary<long, byte[]> _pages = [];
        private long _length;
        private long _position;

        public override bool CanRead => true;

        public override bool CanSeek => true;

        public override bool CanWrite => true;

        public override long Length => _length;

        public override long Position
        {
            get => _position;
            set => _position = value;
        }

        public override void Flush()
        {
        }

        public override int Read(byte[] buffer, int offset, int count) => Read(buffer.AsSpan(offset, count));

        public override int Read(Span<byte> buffer)
        {
            var count = (int)Math.Min(buffer.Length, Math.Max(0, _length - _position));
            buffer = buffer[..count];
            while (!buffer.IsEmpty)
            {
                var pageOffset = (int)(_position % PageSize);
                var chunk = buffer[..Math.Min(buffer.Length, PageSize - pageOffset)];
                if (_pages.TryGetValue(_position / PageSize, out var page))
                {
                    page.AsSpan(pageOffset, chunk.Length).CopyTo(chunk);
                }
                else
                {
                    chunk.Clear();
                }

                _position += chunk.Length;
                buffer = buffer[chunk.Length..];
            }

            return count;
        }

        public override void Write(byte[] buffer, int offset, int count) => Write(buffer.AsSpan(offset, count));

        // Completes synchronously, on the calling thread (the base class writes on the thread pool)
        public override ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default)
        {
            Write(buffer.Span);
            return ValueTask.CompletedTask;
        }

        public override void Write(ReadOnlySpan<byte> buffer)
        {
            while (!buffer.IsEmpty)
            {
                var pageOffset = (int)(_position % PageSize);
                var chunk = buffer[..Math.Min(buffer.Length, PageSize - pageOffset)];
                if (!_pages.TryGetValue(_position / PageSize, out var page) && chunk.ContainsAnyExcept((byte)0))
                {
                    page = new byte[PageSize];
                    _pages.Add(_position / PageSize, page);
                }

                if (page is not null)
                {
                    chunk.CopyTo(page.AsSpan(pageOffset));
                }

                _position += chunk.Length;
                _length = Math.Max(_length, _position);
                buffer = buffer[chunk.Length..];
            }
        }

        public override long Seek(long offset, SeekOrigin origin)
        {
            _position = origin switch
            {
                SeekOrigin.Begin => offset,
                SeekOrigin.Current => _position + offset,
                _ => _length + offset,
            };
            return _position;
        }

        public override void SetLength(long value) => _length = value;
    }

    [Fact]
    public void DocumentsAreComparedByTheirElements()
    {
        static byte[] Create(bool changed)
        {
            using var pixels = new Image<Rgba32>(4, 4);
            var document = new PdfDocument();
            var page = document.Pages.Add(new PdfSize(200, 200));
            var builder = page.CreateContentBuilder()
                .DrawText("Title", PdfFont.GetStandardFont(PdfStandardFont.Helvetica), 12, 10, 180)
                .DrawText(changed ? "Second line changed" : "Second line", PdfFont.GetStandardFont(PdfStandardFont.Helvetica), 12, 10, 160)
                .SetFillRgb(1, 0, 0)
                .Rectangle(changed ? 60 : 50, 50, 40, 40)
                .Fill();
            if (changed)
            {
                builder.SetStrokeGray(0).MoveTo(0, 0).LineTo(200, 200).Stroke();
            }
            else
            {
                builder.DrawImage(PdfImage.FromImage(pixels), 100, 100, 20, 20);
            }

            if (changed)
            {
                document.Pages.Add(new PdfSize(200, 200));
            }

            return document.ToByteArray(new PdfSaveOptions { UseObjectStreams = changed });
        }

        var expectedFile = Create(changed: false);
        var actualFile = Create(changed: true);

        #region Pdf_CompareDocuments
        var expected = PdfDocument.Open(expectedFile);
        var actual = PdfDocument.Open(actualFile);
        var comparison = PdfDocumentComparer.Compare(expected, actual);
        var diff = comparison.ToString();
        #endregion

        Assert.False(comparison.AreEquivalent);
        Assert.HasCount(2, comparison.Pages);
        Assert.Equal(PdfPageChangeKinds.Text | PdfPageChangeKinds.Images | PdfPageChangeKinds.Paths, comparison.Pages[0].Changes);
        Assert.Equal(PdfPageChangeKinds.Added, comparison.Pages[1].Changes);
        Assert.Null(comparison.Pages[1].ExpectedPageIndex);
        Assert.Contains("- text \"Second line\"", diff, StringComparison.Ordinal);
        Assert.Contains("+ text \"Second line changed\"", diff, StringComparison.Ordinal);
        Assert.Contains("- image 4x4", diff, StringComparison.Ordinal);
        Assert.Contains("+ stroke 0 G [0 0 200 200]", diff, StringComparison.Ordinal);
        Assert.Contains("~ fill 1 0 0 rg [50 50 90 90] -> [60 50 100 90]", diff, StringComparison.Ordinal);
        Assert.StartsWith("Page 1: Text, Images, Paths\n", diff, StringComparison.Ordinal);
        Assert.Contains("Page 2: Added\n  + page\n", diff, StringComparison.Ordinal);

        // The same document, written another way, is equivalent
        var same = PdfDocumentComparer.Compare(expected, PdfDocument.Open(expected.ToByteArray(new PdfSaveOptions { Linearize = true })));
        Assert.True(same.AreEquivalent, same.ToString());
        Assert.Equal("", same.ToString());
    }

    [Theory]
    [InlineData(double.NaN)]
    [InlineData(double.PositiveInfinity)]
    [InlineData(double.NegativeInfinity)]
    [InlineData(-1)]
    public void ComparisonToleranceMustBeFiniteAndPositive(double tolerance)
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new PdfComparisonOptions { Tolerance = tolerance });
    }

    [Fact]
    public void ComparisonSeesTheDisplayOfImagesAndTheMatrixOfShadings()
    {
        using var pixels = new Image<Rgba32>(4, 4);
        var document = new PdfDocument();
        var page = document.Pages.Add(new PdfSize(200, 200));
        page.CreateContentBuilder()
            .DrawImage(PdfImage.FromImage(pixels), 100, 100, 20, 20)
            .SaveGraphicsState()
            .PaintShading(PdfShading.Axial(PdfDeviceColorSpace.Rgb, 0, 0, 100, 0, PdfFunction.Exponential(PdfColor.FromRgb(0, 0, 0), PdfColor.FromRgb(1, 1, 1))))
            .RestoreGraphicsState();
        var bytes = document.ToByteArray();
        var expected = PdfPageElements.Create(PdfDocument.Open(bytes).Pages[0]);

        // The same image data, inverted by its decode array
        var inverted = PdfDocument.Open(bytes);
        inverted.Pages[0].GetImages()[0].Dictionary[PdfName.Create("Decode")] = PdfArray.FromNumbers(1, 0, 1, 0, 1, 0);
        Assert.Equal(PdfPageChangeKinds.Images, PdfDocumentComparer.Compare(expected, PdfPageElements.Create(inverted.Pages[0])).Changes);

        // The same image, with a name and other entries that do not change what it shows
        var renamed = PdfDocument.Open(bytes);
        var dictionary = renamed.Pages[0].GetImages()[0].Dictionary;
        var entries = dictionary.ToList();
        dictionary.Clear();
        dictionary[PdfNames.Name] = PdfName.Create("Logo");
        foreach (var (key, value) in Enumerable.Reverse(entries))
        {
            dictionary[key] = value;
        }

        dictionary[PdfName.Create("Interpolate")] = PdfBoolean.True;
        Assert.Equal(PdfPageChangeKinds.None, PdfDocumentComparer.Compare(expected, PdfPageElements.Create(renamed.Pages[0])).Changes);

        // The same image, in a layer that can hide it
        var layered = PdfDocument.Open(bytes);
        layered.Pages[0].GetImages()[0].Dictionary[PdfName.Create("OC")] = new PdfDictionary { [PdfNames.Type] = PdfName.Create("OCG"), [PdfNames.Name] = PdfString.FromText("Layer") };
        Assert.Equal(PdfPageChangeKinds.Images, PdfDocumentComparer.Compare(expected, PdfPageElements.Create(layered.Pages[0])).Changes);

        // The same shading, sheared: the bounds of the unit square do not show it
        var sheared = new PdfDocument();
        sheared.Pages.Add(new PdfSize(200, 200)).CreateContentBuilder()
            .DrawImage(PdfImage.FromImage(pixels), 100, 100, 20, 20)
            .SaveGraphicsState()
            .Transform(new PdfMatrix(1, 0, 1, 1, 0, 0))
            .PaintShading(PdfShading.Axial(PdfDeviceColorSpace.Rgb, 0, 0, 100, 0, PdfFunction.Exponential(PdfColor.FromRgb(0, 0, 0), PdfColor.FromRgb(1, 1, 1))))
            .RestoreGraphicsState();
        Assert.Equal(PdfPageChangeKinds.Shadings, PdfDocumentComparer.Compare(expected, PdfPageElements.Create(PdfDocument.Open(sheared.ToByteArray()).Pages[0])).Changes);
        Assert.Equal(PdfPageChangeKinds.None, PdfDocumentComparer.Compare(expected, PdfPageElements.Create(PdfDocument.Open(bytes).Pages[0])).Changes);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ComparisonIgnoresTheLosslessCompressionOfImages(bool hasAlpha)
    {
        using Image pixels = hasAlpha
            ? Image.ImportPixelData<Rgba32>([new Rgba32(255, 0, 0, 10), new Rgba32(0, 0, 255, 200)], 2, 1)
            : Image.ImportPixelData<Rgb24>([new Rgb24(255, 0, 0), new Rgb24(0, 0, 255)], 2, 1);
        var document = new PdfDocument();
        document.Pages.Add(new PdfSize(100, 100)).CreateContentBuilder().DrawImage(PdfImage.FromImage(pixels), 0, 0, 20, 20);
        var raw = PdfDocument.Open(document.ToByteArray(new PdfSaveOptions { CompressStreams = false }));
        var compressed = PdfDocument.Open(document.ToByteArray());
        Assert.Empty(raw.Pages[0].GetImages()[0].Filters);
        Assert.HasCount(1, compressed.Pages[0].GetImages()[0].Filters);

        var comparison = PdfDocumentComparer.Compare(raw, compressed);
        Assert.True(comparison.AreEquivalent, comparison.ToString());

        // Other samples, or samples shown in another way
        var image = PdfReference.ResolveIfReference(compressed.Pages[0].GetImages()[0].Reference!);
        var samples = ((PdfStream)image).GetDecodedData();
        samples[0] = 254;
        ((PdfStream)image).SetData(samples);
        Assert.Equal(PdfPageChangeKinds.Images, PdfDocumentComparer.Compare(raw, compressed).Pages[0].Changes);

        var inverted = PdfDocument.Open(document.ToByteArray());
        inverted.Pages[0].GetImages()[0].Dictionary[PdfNames.Decode] = PdfArray.FromNumbers(1, 0, 1, 0, 1, 0);
        Assert.Equal(PdfPageChangeKinds.Images, PdfDocumentComparer.Compare(raw, inverted).Pages[0].Changes);
    }

    [Fact]
    public void ComparisonOfImagesThatCannotBeDecodedUsesTheirEncodedData()
    {
        static PdfPageElements Create(byte[] data, string filter)
        {
            var document = new PdfDocument();
            using var pixels = new Image<Rgb24>(2, 1);
            document.Pages.Add(new PdfSize(100, 100)).CreateContentBuilder().DrawImage(PdfImage.FromImage(pixels), 0, 0, 20, 20);
            var image = (PdfStream)PdfReference.ResolveIfReference(document.Pages[0].GetImages()[0].Reference!);
            image.SetEncodedData(data, PdfName.Create(filter));
            return PdfPageElements.Create(document.Pages[0]);
        }

        var expected = Create([1, 2, 3], "Unknown");
        Assert.Equal(PdfPageChangeKinds.None, PdfDocumentComparer.Compare(expected, Create([1, 2, 3], "Unknown")).Changes);
        Assert.Equal(PdfPageChangeKinds.Images, PdfDocumentComparer.Compare(expected, Create([1, 2, 4], "Unknown")).Changes);
        Assert.Equal(PdfPageChangeKinds.Images, PdfDocumentComparer.Compare(expected, Create([1, 2, 3], "Other")).Changes);
    }

    [Fact]
    public void ComparisonSeesTheReflectionsAndTheRotationsOfImages()
    {
        static PdfPageElements Create(PdfMatrix matrix)
        {
            using var pixels = Image.ImportPixelData<Rgb24>([new Rgb24(255, 0, 0), new Rgb24(0, 0, 255)], 2, 1);
            var document = new PdfDocument();
            document.Pages.Add(new PdfSize(100, 100)).CreateContentBuilder().Transform(matrix).DrawImage(PdfImage.FromImage(pixels), 0, 0, 20, 20);
            return PdfPageElements.Create(document.Pages[0]);
        }

        var expected = Create(PdfMatrix.Identity);
        foreach (var matrix in new[] { new PdfMatrix(-1, 0, 0, 1, 20, 0), new PdfMatrix(1, 0, 0, -1, 0, 20), new PdfMatrix(0, 1, -1, 0, 20, 0) })
        {
            var comparison = PdfDocumentComparer.Compare(expected, Create(matrix));
            Assert.Equal(PdfPageChangeKinds.ImagePlacements, comparison.Changes);
            Assert.Contains("matrix [20 0 0 20 0 0] -> ", Assert.Single(comparison.Details), StringComparison.Ordinal);
        }

        Assert.Equal(PdfPageChangeKinds.None, PdfDocumentComparer.Compare(expected, Create(new PdfMatrix(1, 0, 0, 1, 0.4, -0.4))).Changes);
    }

    [Fact]
    public void ComparisonSeesTheMovesOfTheVisibleBox()
    {
        static PdfPageElements Create(PdfRectangle crop)
        {
            var document = new PdfDocument();
            var page = document.Pages.Add(new PdfSize(100, 100));
            page.CreateContentBuilder().Rectangle(0, 0, 20, 20).Fill();
            page.CropBox = crop;
            return PdfPageElements.Create(page);
        }

        var expected = Create(new PdfRectangle(0, 0, 50, 50));
        var moved = PdfDocumentComparer.Compare(expected, Create(new PdfRectangle(50, 50, 100, 100)));
        Assert.Equal(PdfPageChangeKinds.VisibleBox, moved.Changes);
        Assert.Equal(["~ visible box [0 0 50 50] -> [50 50 100 100]"], moved.Details);
        Assert.Equal(PdfPageChangeKinds.None, PdfDocumentComparer.Compare(expected, Create(new PdfRectangle(0.4, 0.4, 50.4, 50.4))).Changes);
        Assert.Equal(PdfPageChangeKinds.Size, PdfDocumentComparer.Compare(expected, Create(new PdfRectangle(0, 0, 60, 50))).Changes);
        Assert.Equal(PdfPageChangeKinds.Size | PdfPageChangeKinds.VisibleBox, PdfDocumentComparer.Compare(expected, Create(new PdfRectangle(10, 0, 50, 50))).Changes);
    }

    [Theory]
    [InlineData("cs", "scn", "f")]
    [InlineData("CS", "SCN", "S")]
    public void ComparisonSeesTheColorSpaceOfTheColors(string selectSpace, string setColor, string paint)
    {
        var expected = Create("/Red {cs} 1 {scn}", "Red", "Spot red", "1 0 0");

        // The same color under another name, then another colorant and another tint under the same name
        AssertEquivalent(expected, Create("/Spot {cs} 1 {scn}", "Spot", "Spot red", "1 0 0"));
        var green = PdfDocumentComparer.Compare(expected, Create("/Red {cs} 1 {scn}", "Red", "Spot green", "1 0 0"));
        Assert.Equal(PdfPageChangeKinds.Paths, green.Changes);
        Assert.Equal(PdfPageChangeKinds.Paths, PdfDocumentComparer.Compare(expected, Create("/Red {cs} 1 {scn}", "Red", "Spot red", "0 1 0")).Changes);
        Assert.Equal(PdfPageChangeKinds.Paths, PdfDocumentComparer.Compare(expected, Create("/Red {cs} 0.5 {scn}", "Red", "Spot red", "1 0 0")).Changes);
        Assert.Equal(PdfPageChangeKinds.Paths, PdfDocumentComparer.Compare(expected, Create("/Red {cs}", "Red", "Spot red", "1 0 0")).Changes);

        // The diff tells the two colors apart
        Assert.HasCount(2, green.Details);
        Assert.NotEqual(green.Details[0][2..], green.Details[1][2..]);
        var path = Assert.Single(expected.Paths);
        Assert.Equal("1 " + setColor, paint == "f" ? path.FillColor : path.StrokeColor);
        Assert.NotNull(paint == "f" ? path.FillDigest : path.StrokeDigest);
        Assert.Null(paint == "f" ? path.StrokeDigest : path.FillDigest);

        PdfPageElements Create(string color, string name, string colorant, string tint)
        {
            return CreateElements(
                color.Replace("{cs}", selectSpace, StringComparison.Ordinal).Replace("{scn}", setColor, StringComparison.Ordinal) + " 100 100 50 50 re " + paint,
                "/ColorSpace",
                $"<< /{name} [/Separation /{colorant.Replace(" ", "#20", StringComparison.Ordinal)} /DeviceRGB << /FunctionType 2 /Domain [0 1] /C0 [1 1 1] /C1 [{tint}] /N 1 >>] >>");
        }
    }

    [Theory]
    [InlineData("cs", "scn", "f")]
    [InlineData("CS", "SCN", "S")]
    public void ComparisonSeesTheCellAndTheMatrixOfThePatterns(string selectSpace, string setColor, string paint)
    {
        var expected = Create("P1", "1 0 0 rg 0 0 5 5 re f", 0);
        AssertEquivalent(expected, Create("P2", "1 0 0 rg 0 0 5 5 re f", 0));
        AssertEquivalent(expected, Create("P1", "1 0 0 rg 0 0 5 5 re f", 0.25));
        Assert.Equal(PdfPageChangeKinds.Paths, PdfDocumentComparer.Compare(expected, Create("P1", "0 0 1 rg 0 0 5 5 re f", 0)).Changes);
        var moved = PdfDocumentComparer.Compare(expected, Create("P1", "1 0 0 rg 0 0 5 5 re f", 3));
        Assert.Equal(PdfPageChangeKinds.Paths, moved.Changes);
        Assert.Equal(["~ pattern [1 0 0 1 0 0] -> [1 0 0 1 3 0]"], moved.Details);

        PdfPageElements Create(string name, string cell, double x)
        {
            var document = CreateDocument($"/Pattern {selectSpace} /{name} {setColor} 100 100 50 50 re {paint}");
            var pattern = new PdfStream();
            pattern.SetData(Encoding.ASCII.GetBytes(cell));
            pattern.Dictionary[PdfName.Create("PatternType")] = PdfInteger.Get(1);
            pattern.Dictionary[PdfName.Create("PaintType")] = PdfInteger.Get(1);
            pattern.Dictionary[PdfName.Create("TilingType")] = PdfInteger.Get(1);
            pattern.Dictionary[PdfNames.BBox] = PdfArray.FromNumbers(0, 0, 10, 10);
            pattern.Dictionary[PdfName.Create("XStep")] = PdfInteger.Get(10);
            pattern.Dictionary[PdfName.Create("YStep")] = PdfInteger.Get(10);
            pattern.Dictionary[PdfNames.Matrix] = PdfArray.FromNumbers(1, 0, 0, 1, x, 0);
            document.Pages[0].Resources![PdfNames.Pattern] = new PdfDictionary { [PdfName.Create(name)] = document.Objects.Add(pattern) };
            return PdfPageElements.Create(PdfDocument.Open(document.ToByteArray()).Pages[0]);
        }
    }

    [Fact]
    public void ComparisonSeesTheShadingPatternsOfTheStrokes()
    {
        var expected = Create("/Pattern CS /P1 SCN 10 10 50 50 re S", "P1", 0, 1);
        AssertEquivalent(expected, Create("/Pattern CS /P2 SCN 10 10 50 50 re S", "P2", 0, 1));
        Assert.Equal(PdfPageChangeKinds.Paths, PdfDocumentComparer.Compare(expected, Create("/Pattern CS /P1 SCN 10 10 50 50 re S", "P1", 0, 0.5)).Changes);
        Assert.Equal(PdfPageChangeKinds.Paths, PdfDocumentComparer.Compare(expected, Create("/Pattern CS /P1 SCN 10 10 50 50 re S", "P1", 5, 1)).Changes);

        // The shading that fills a path is compared as the shadings are: a move is a move of the shading
        var filled = Create("/Pattern cs /P1 scn 10 10 50 50 re f", "P1", 0, 1);
        AssertEquivalent(filled, Create("/Pattern cs /P2 scn 10 10 50 50 re f", "P2", 0.25, 1));
        Assert.Equal(PdfPageChangeKinds.Shadings, PdfDocumentComparer.Compare(filled, Create("/Pattern cs /P1 scn 10 10 50 50 re f", "P1", 5, 1)).Changes);
        Assert.Equal(PdfPageChangeKinds.Paths | PdfPageChangeKinds.Shadings, PdfDocumentComparer.Compare(filled, Create("/Pattern cs /P1 scn 10 10 50 50 re f", "P1", 0, 0.5)).Changes);

        static PdfPageElements Create(string content, string name, double x, double red) => CreateElements(
            content,
            "/Pattern",
            string.Create(CultureInfo.InvariantCulture, $"<< /{name} << /PatternType 2 /Matrix [1 0 0 1 {x} 0] /Shading << /ShadingType 2 /ColorSpace /DeviceRGB /Coords [0 0 100 0] /Function << /FunctionType 2 /Domain [0 1] /C0 [0 0 0] /C1 [{red} 0 0] /N 1 >> >> >> >>"));
    }

    [Fact]
    public void ThePagesComparedInPartAreNotEquivalent()
    {
        const int MaxPaths = 100_000;
        var complete = Create(MaxPaths, "");
        Assert.False(complete.IsTruncated);
        AssertEquivalent(complete, complete);

        var truncated = Create(MaxPaths, "1 0 0 rg 100 100 50 50 re f");
        Assert.True(truncated.IsTruncated);
        Assert.HasCount(MaxPaths, truncated.Paths);
        var comparison = PdfDocumentComparer.Compare(complete, truncated);
        Assert.Equal(PdfPageChangeKinds.Truncated, comparison.Changes);
        Assert.HasCount(1, comparison.Details);
        Assert.Equal(PdfPageChangeKinds.Truncated, PdfDocumentComparer.Compare(truncated, truncated).Changes);

        static PdfPageElements Create(int count, string end) => PdfPageElements.Create(CreateDocument(string.Concat(Enumerable.Repeat("0 0 9 9 re f\n", count)) + end).Pages[0]);
    }

    [Fact]
    public void TheFormsDoNotContinueThePathOfTheirParent()
    {
        var document = CreateDocument("0 0 m /Fm Do 10 10 l f");
        var form = new PdfStream();
        form.SetData("50 50 m 60 60 l"u8);
        form.Dictionary[PdfNames.Subtype] = PdfNames.Form;
        form.Dictionary[PdfNames.BBox] = PdfArray.FromNumbers(0, 0, 100, 100);
        document.Pages[0].Resources![PdfNames.XObject] = new PdfDictionary { [PdfName.Create("Fm")] = document.Objects.Add(form) };

        Assert.Equal(new PdfRectangle(0, 0, 10, 10), Assert.Single(PdfPageElements.Create(document.Pages[0]).Paths).Bounds);
    }

    [Fact]
    public void AShadingPaintedManyTimesIsHashedOnce()
    {
        const int Length = 1_000_000;
        var document = CreateDocument(string.Concat(Enumerable.Repeat("/S1 sh /Pattern cs /P1 scn 0 0 9 9 re f\n", 500)));
        var mesh = new PdfStream();
        mesh.SetData(new byte[Length]);
        mesh.Dictionary[PdfName.Create("ShadingType")] = PdfInteger.Get(4);
        var resources = document.Pages[0].Resources!;
        var reference = document.Objects.Add(mesh);
        resources[PdfNames.Shading] = new PdfDictionary { [PdfName.Create("S1")] = reference };
        resources[PdfNames.Pattern] = new PdfDictionary { [PdfName.Create("P1")] = new PdfDictionary { [PdfName.Create("PatternType")] = PdfInteger.Get(2), [PdfNames.Shading] = reference } };
        var page = PdfDocument.Open(document.ToByteArray()).Pages[0];

        // Each digest decodes the data again
        var before = GC.GetAllocatedBytesForCurrentThread();
        var elements = PdfPageElements.Create(page);
        var allocated = GC.GetAllocatedBytesForCurrentThread() - before;

        Assert.HasCount(1000, elements.Shadings);
        Assert.HasCount(1, elements.Shadings.Select(shading => shading.Digest).Distinct());
        Assert.True(allocated < 20L * Length, $"{allocated} bytes are allocated");
    }

    [Fact]
    public void TheElementsOfADrawingAreReadWithoutAnObjectPerOperand()
    {
        const int Count = 10_000;
        var page = CreateDocument(string.Concat(Enumerable.Range(0, Count).Select(i => string.Create(CultureInfo.InvariantCulture, $"0.{i % 10} 0.5 1 rg {i % 500}.25 {i / 25}.5 m {(i % 500) + 10} {i / 25} l {(i % 500) + 10} {(i / 25) + 3} l f\n")))).Pages[0];

        // The content is parsed for the text, the images and the paths
        var parsing = Measure(() => page.GetImages());
        var elements = Measure(() => Assert.HasCount(Count, PdfPageElements.Create(page).Paths));
        var colorants = Measure(() => Assert.HasCount(2, PdfSeparations.GetColorants(page).ProcessColorants));

        Assert.True(elements < (3 * parsing) + 2_000_000, $"{elements} bytes are allocated for the elements, {parsing} for the parsing");
        Assert.True(colorants < parsing + 2_000_000, $"{colorants} bytes are allocated for the colorants, {parsing} for the parsing");

        static long Measure(Action action)
        {
            action();
            var before = GC.GetAllocatedBytesForCurrentThread();
            action();
            return GC.GetAllocatedBytesForCurrentThread() - before;
        }
    }

    private static void AssertEquivalent(PdfPageElements expected, PdfPageElements actual)
    {
        var comparison = PdfDocumentComparer.Compare(expected, actual);
        Assert.True(comparison.Changes is PdfPageChangeKinds.None, string.Join("\n", comparison.Details));
    }

    private static PdfDocument CreateDocument(string content)
    {
        var document = new PdfDocument();
        document.Pages.Add(new PdfSize(400, 400)).CreateContentBuilder().AppendRawContent(Encoding.ASCII.GetBytes(content));
        return document;
    }

    private static PdfPageElements CreateElements(string content, string category, string resources) => PdfPageElements.Create(PdfDocument.Open(new HandWrittenPdf()
        .Add(1, "<< /Type /Catalog /Pages 2 0 R >>")
        .Add(2, "<< /Type /Pages /Kids [3 0 R] /Count 1 >>")
        .Add(3, $"<< /Type /Page /Parent 2 0 R /MediaBox [0 0 400 400] /Contents 4 0 R /Resources << {category} {resources} >> >>")
        .Add(4, HandWrittenPdf.Stream(content))
        .ToArray()).Pages[0]);

    [Fact]
    public void ElementsCloseToEachOtherAreNotAllCompared()
    {
        const int Count = 5_000;
        const double Tolerance = 0.5;
        var tests = 0;
        var matcher = new PdfElementMatcher<(double X, double Y)>(item => (item.X, item.Y, item.X + 100, item.Y + 100), IsAtSamePlace, Tolerance);
        for (var i = 0; i < Count; i++)
        {
            matcher.Add((i * 0.05 / Count, 0));
        }

        // The elements are close to each other, and all a little farther than the tolerance from those searched
        for (var i = 0; i < Count; i++)
        {
            Assert.False(matcher.TryTakeAtSamePlace(((i * 0.05 / Count) + 1.15, 0)));
        }

        Assert.True(tests <= 2 * Count, $"{tests} pairs are tested");

        // The elements at the same place are taken in their order: the first one left is found again and again
        for (var i = 0; i < Count; i++)
        {
            Assert.True(matcher.TryTakeAtSamePlace((0.025, 0)));
        }

        Assert.Empty(matcher.GetRemaining());
        Assert.True(tests <= 100 * Count, $"{tests} pairs are tested");

        bool IsAtSamePlace((double X, double Y) left, (double X, double Y) right)
        {
            tests++;
            return Math.Abs(left.X - right.X) <= Tolerance && Math.Abs(left.Y - right.Y) <= Tolerance;
        }
    }

    [Theory]
    [InlineData(0)]
    [InlineData(0.5)]
    [InlineData(1e6)]
    [InlineData(double.PositiveInfinity)]
    [SuppressMessage("Security", "CA5394:Do not use insecure randomness", Justification = "The places are reproducible")]
    public void ElementsAreMatchedInOrder(double tolerance)
    {
        var random = new Random(42);
        double[] special = [double.NaN, double.PositiveInfinity, double.NegativeInfinity, 1e300, -1e300, 1e12];
        (double, double, double, double) CreatePlace() => (Next(), Next(), 0, 1);
        double Next() => random.Next(20) == 0 ? special[random.Next(special.Length)] : random.Next(40) / 4.0;
        bool AreClose(double left, double right) => left.Equals(right) || Math.Abs(left - right) <= tolerance;
        for (var run = 0; run < 20; run++)
        {
            var items = Enumerable.Range(0, 100).Select(id => (Id: id, Place: CreatePlace())).ToList();
            var matcher = new PdfElementMatcher<(int Id, (double, double, double, double) Place)>(item => item.Place, IsAtSamePlace, tolerance);
            items.ForEach(matcher.Add);
            for (var i = 0; i < 150; i++)
            {
                // The first element left at the place, as a scan of the elements finds it
                var item = (Id: -1, Place: CreatePlace());
                var index = items.FindIndex(candidate => IsAtSamePlace(item, candidate));
                Assert.Equal(index >= 0, matcher.TryTakeAtSamePlace(item));
                if (index >= 0)
                {
                    items.RemoveAt(index);
                }

                Assert.Equal(items.Select(value => value.Id), matcher.GetRemaining().Select(value => value.Id));
            }

            foreach (var item in items)
            {
                Assert.True(matcher.TryTakeFirst(out var first));
                Assert.Equal(item.Id, first.Id);
            }

            Assert.False(matcher.TryTakeFirst(out _));
        }

        bool IsAtSamePlace((int Id, (double, double, double, double) Place) left, (int Id, (double, double, double, double) Place) right)
        {
            return AreClose(left.Place.Item1, right.Place.Item1) && AreClose(left.Place.Item2, right.Place.Item2) && AreClose(left.Place.Item3, right.Place.Item3) && AreClose(left.Place.Item4, right.Place.Item4);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void TheDecodeArrayMapsTheSamplesOfJpegImages(bool rgb)
    {
        using Image pixels = rgb
            ? Image.ImportPixelData<Rgb24>([.. Enumerable.Repeat(new Rgb24(32, 128, 200), 64)], 8, 8)
            : Image.ImportPixelData<Gray8>([.. Enumerable.Repeat(new Gray8(32), 64)], 8, 8);
        var document = new PdfDocument();
        document.Pages.Add(new PdfSize(8, 8)).CreateContentBuilder().DrawImage(PdfImage.FromImageAsJpeg(pixels), 0, 0, 8, 8);

        Check(null, rgb ? (32, 128, 200) : (32, 32, 32));
        Check([0, 1, 0, 1, 0, 1], rgb ? (32, 128, 200) : (32, 32, 32));
        Check([1, 0, 1, 0, 1, 0], rgb ? (223, 127, 55) : (223, 223, 223));
        Check([0, 0.5, 0, 1, 1, 1], rgb ? (16, 128, 255) : (16, 16, 16));

        void Check(double[]? decode, (int R, int G, int B) expected)
        {
            var dictionary = document.Pages[0].GetImages()[0].Dictionary;
            dictionary[PdfNames.Decode] = decode is null ? null : PdfArray.FromNumbers(decode.AsSpan(0, rgb ? 6 : 2));
            var page = PdfDocument.Open(document.ToByteArray()).Pages[0];
            using var extracted = page.GetImages()[0].Decode();
            using var rendered = PdfRenderer.RenderPage(page, new PdfRenderOptions { Dpi = 72, UseSystemFonts = false });
            foreach (var pixel in new[] { GetPixel(extracted!), GetPixel(rendered) })
            {
                Assert.InRange(pixel.R, expected.R - 3, expected.R + 3);
                Assert.InRange(pixel.G, expected.G - 3, expected.G + 3);
                Assert.InRange(pixel.B, expected.B - 3, expected.B + 3);
                Assert.Equal(255, pixel.A);
            }
        }

        static Rgba32 GetPixel(Image image)
        {
            using var rgba = image.CloneAs<Rgba32>();
            var values = new Rgba32[rgba.Width * rgba.Height];
            rgba.Frames[0].CopyPixelDataTo(values);
            return values[values.Length / 2];
        }
    }

    [Fact]
    public void TheDecodeArrayMapsTheValuesOfAJpegSoftMask()
    {
        using var pixels = Image.ImportPixelData<Rgba32>([.. Enumerable.Repeat(new Rgba32(10, 20, 30, 64), 64)], 8, 8);
        using var gray = Image.ImportPixelData<Gray8>([.. Enumerable.Repeat(new Gray8(64), 64)], 8, 8);
        using var jpeg = new MemoryStream();
        gray.Save(jpeg, new Imaging.Formats.JpegEncoder());
        var document = new PdfDocument();
        document.Pages.Add(new PdfSize(8, 8)).CreateContentBuilder().DrawImage(PdfImage.FromImage(pixels), 0, 0, 8, 8);
        var softMask = document.Pages[0].GetImages()[0].SoftMask!;
        softMask.SetEncodedData(jpeg.ToArray(), PdfNames.DCTDecode);
        softMask.Dictionary[PdfNames.Decode] = PdfArray.FromNumbers(1, 0);

        using var image = PdfDocument.Open(document.ToByteArray()).Pages[0].GetImages()[0].Decode();

        var values = new Rgba32[64];
        image!.Frames[0].CopyPixelDataTo(values);
        Assert.All(values, value => Assert.InRange(value.A, 191 - 2, 191 + 2));
    }

    [Fact]
    public void FormsInheritTheColorsOfTheirCaller()
    {
        static PdfPageElements Create(double red)
        {
            var document = new PdfDocument();
            var page = document.Pages.Add(new PdfSize(200, 200));
            var form = document.CreateForm(new PdfRectangle(0, 0, 10, 10));
            form.CreateContentBuilder().Rectangle(0, 0, 10, 10).Fill();
            page.CreateContentBuilder().SetFillRgb(red, 0, 1 - red).DrawForm(form);
            return PdfPageElements.Create(PdfDocument.Open(document.ToByteArray()).Pages[0]);
        }

        var red = Create(1);

        Assert.Equal("1 0 0 rg", Assert.Single(red.Paths).FillColor);
        Assert.Equal(PdfPageChangeKinds.Paths, PdfDocumentComparer.Compare(red, Create(0)).Changes);
    }

    [Fact]
    public void PageElementsFollowTheTransformations()
    {
        var document = new PdfDocument();
        var page = document.Pages.Add(new PdfSize(200, 200));
        var form = document.CreateForm(new PdfRectangle(0, 0, 10, 10));
        form.CreateContentBuilder().Rectangle(0, 0, 10, 10).Fill();
        page.CreateContentBuilder()
            .SaveGraphicsState().Translate(100, 50).Scale(2, 2).DrawForm(form).RestoreGraphicsState()
            .PaintShading(PdfShading.Axial(PdfDeviceColorSpace.Rgb, 0, 0, 100, 0, PdfFunction.Exponential(PdfColor.FromRgb(0, 0, 0), PdfColor.FromRgb(1, 1, 1))))
            .MoveTo(0, 0).LineTo(10, 0).EndPath()
            .SetFillCmyk(0, 1, 0, 0).SetStrokeRgb(0, 0, 1).Rectangle(5, 5, 10, 10).FillAndStroke();
        var read = PdfDocument.Open(document.ToByteArray());

        var elements = PdfPageElements.Create(read.Pages[0]);

        Assert.Equal(
            [
                new PdfPathElement(new PdfRectangle(100, 50, 120, 70), PdfPathPaint.Fill, null, null),
                new PdfPathElement(new PdfRectangle(5, 5, 15, 15), PdfPathPaint.FillAndStroke, "0 1 0 0 k", "0 0 1 RG"),
            ],
            elements.Paths);
        var shading = Assert.Single(elements.Shadings);
        Assert.Equal(2, shading.ShadingType);
        Assert.Equal(200, elements.Width);
        Assert.Equal(200, elements.Height);
    }

    [Fact]
    public void HeadersAndFootersAreStamped()
    {
        var document = new PdfDocument();
        document.Pages.Add(PdfSize.A4);
        document.Pages.Add(PdfSize.A4).Rotation = 90;
        document.Pages.Add(PdfSize.A4);
        document.PageLabels.Set(0, new PdfPageLabel(PdfPageLabelStyle.LowercaseRoman));

        #region Pdf_HeaderFooter
        document.AddHeaderFooter(new PdfHeaderFooterOptions
        {
            HeaderLeft = "Annual report",
            HeaderRight = "{date}",
            FooterCenter = "Page {page} of {pages}",
            FooterRight = "{{{label}}}",
            Date = new DateTimeOffset(2026, 3, 1, 0, 0, 0, TimeSpan.Zero),
            FontSize = 9,
        });
        #endregion

        var read = PdfDocument.Open(document.ToByteArray());
        var first = read.Pages[0].ExtractTextLayout().Lines;
        Assert.Equal(["Annual report 2026-03-01", "Page 1 of 3 {i}"], first.Select(line => line.Text));

        // The header is near the top of the page, the footer near its bottom
        Assert.InRange(first[0].Bounds.Top, 842 - 37, 842 - 30);
        Assert.InRange(first[1].Bounds.Bottom, 30, 37);
        Assert.InRange(first[1].Words[^1].Bounds.Right, 595 - 37, 595 - 35);

        // The rotated page: the texts are at the top and the bottom of the page as it is displayed
        var rotated = read.Pages[1].ExtractTextLayout().Lines;
        Assert.Equal(["Annual report 2026-03-01", "Page 2 of 3 {ii}"], rotated.Select(line => line.Text));
        Assert.Equal(90, Math.Round(rotated[0].Glyphs[0].Angle, MidpointRounding.AwayFromZero));
        Assert.Contains("/Artifact <</Type /Pagination /Subtype /Footer>> BDC", Encoding.Latin1.GetString(read.Pages[2].GetContentData()), StringComparison.Ordinal);
    }

    [Fact]
    public void BatesNumbersAreContinuousAcrossDocuments()
    {
        var first = new PdfDocument();
        first.Pages.Add(PdfSize.A4);
        first.Pages.Add(PdfSize.A4);
        var second = new PdfDocument();
        second.Pages.Add(PdfSize.A4);

        #region Pdf_BatesNumbering
        var ranges = PdfBates.Apply([first, second], new PdfHeaderFooterOptions
        {
            FooterRight = "{bates}",
            Bates = new PdfBatesNumbering { Prefix = "ABC", Digits = 6, StartNumber = 41 },
        });
        #endregion

        Assert.Equal(["ABC000041 - ABC000042", "ABC000043 - ABC000043"], ranges.Select(range => range.ToString()));
        Assert.Equal(43, ranges[1].FirstNumber);
        Assert.Equal("ABC000042", PdfDocument.Open(first.ToByteArray()).Pages[1].ExtractText());
        Assert.Equal("ABC000043", PdfDocument.Open(second.ToByteArray()).Pages[0].ExtractText());
    }

    [Fact]
    public void BatesNumbersCountTheStampedPagesOnly()
    {
        static PdfDocument Create()
        {
            var document = new PdfDocument();
            document.Pages.Add(PdfSize.A4);
            document.Pages.Add(PdfSize.A4);
            document.Pages.Add(PdfSize.A4);
            return document;
        }

        var first = Create();
        var second = Create();

        var ranges = PdfBates.Apply([first, second], new PdfHeaderFooterOptions { FooterRight = "{bates}", FirstPageIndex = 1, Bates = new PdfBatesNumbering() });

        Assert.Equal([(1L, 2L), (3L, 4L)], ranges.Select(range => (range.FirstNumber, range.LastNumber)));
        Assert.Equal("", PdfDocument.Open(second.ToByteArray()).Pages[0].ExtractText());
        Assert.Equal("000003", PdfDocument.Open(second.ToByteArray()).Pages[1].ExtractText());
    }

    [Fact]
    public void BatesNumbersThatAreTooLargeLeaveTheDocumentsUnchanged()
    {
        var first = new PdfDocument();
        first.Pages.Add(PdfSize.A4);
        first.Pages.Add(PdfSize.A4);
        var second = new PdfDocument();
        second.Pages.Add(PdfSize.A4);
        var before = (first.ToByteArray(), second.ToByteArray());
        static PdfHeaderFooterOptions Create(long start) => new() { FooterRight = "{bates}", Bates = new PdfBatesNumbering { StartNumber = start } };

        Assert.Throws<ArgumentException>(() => first.AddHeaderFooter(Create(long.MaxValue)));
        Assert.Throws<ArgumentException>(() => PdfBates.Apply([first], Create(long.MaxValue)));
        Assert.Throws<ArgumentException>(() => PdfBates.Apply([first, second], Create(long.MaxValue - 1)));
        Assert.Throws<ArgumentException>(() => PdfBates.Apply([first, new PdfDocument()], Create(long.MaxValue - 1)));
        Assert.Throws<ArgumentNullException>(() => PdfBates.Apply([first, null!], Create(1)));
        Assert.Equal(before.Item1, first.ToByteArray());
        Assert.Equal(before.Item2, second.ToByteArray());

        // The last number is the greatest one
        var ranges = PdfBates.Apply([first, second], Create(long.MaxValue - 2));
        Assert.Equal([(long.MaxValue - 2, long.MaxValue - 1), (long.MaxValue, long.MaxValue)], ranges.Select(range => (range.FirstNumber, range.LastNumber)));
        Assert.Equal("9223372036854775807", PdfDocument.Open(second.ToByteArray()).Pages[0].ExtractText());
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(double.NaN)]
    [InlineData(double.PositiveInfinity)]
    [InlineData(double.NegativeInfinity)]
    public void InvalidHeaderFooterMarginsAreRejected(double margin)
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new PdfHeaderFooterOptions { Margin = margin });
        Assert.Equal(0, new PdfHeaderFooterOptions { Margin = 0 }.Margin);
    }

    [Theory]
    [InlineData("{unknown}")]
    [InlineData("{page")]
    [InlineData("page}")]
    [InlineData("{date}")]
    [InlineData("{bates}")]
    [InlineData("\u4E2D")]
    public void InvalidHeaderFooterTextsAreRejected(string text)
    {
        var document = new PdfDocument();
        document.Pages.Add(PdfSize.A4);
        var before = document.ToByteArray();

        Assert.Throws<ArgumentException>(() => document.AddHeaderFooter(new PdfHeaderFooterOptions { FooterCenter = text }));
        Assert.Equal(before, document.ToByteArray());
        Assert.Throws<ArgumentException>(() => PdfBates.Apply([document], new PdfHeaderFooterOptions { FooterCenter = "{bates}" }));
    }

    [Fact]
    public void AccessibilityOfAConformingDocumentHasNoIssues()
    {
        var font = PdfFont.Load(File.ReadAllBytes(TestHarness.RepositoryPaths.Fonts / "noto-sans" / "NotoSans-Regular.subset.ttf"));
        var document = new PdfDocument { PdfUAConformance = PdfUAConformance.PdfUA1, Language = "en-US" };
        document.Information.Title = "Report";
        var root = document.StructureTree.AddElement("Document");
        var heading = root.AddElement("H1");
        var figure = root.AddElement("Figure");
        figure.AlternateDescription = "A blue square";
        document.Pages.Add(PdfSize.A4).CreateContentBuilder()
            .BeginStructureElement(heading).DrawText("Title", font, 24, 60, 760).EndMarkedContent()
            .BeginStructureElement(figure).SetFillRgb(0, 0, 1).Rectangle(60, 600, 100, 100).Fill().EndMarkedContent()
            .BeginArtifact(PdfArtifactType.Pagination).DrawText("1", font, 10, 300, 40).EndMarkedContent();
        var file = document.ToByteArray();

        #region Pdf_InspectAccessibility
        var report = PdfAccessibilityInspector.Inspect(PdfDocument.Open(file));
        foreach (var issue in report.Issues)
        {
            Assert.Fail(issue.ToString()); // such as "MissingAlternateText (page 1): A Figure has no alternate text (/Alt)"
        }
        #endregion

        Assert.True(report.IsTagged);
        Assert.True(report.HasNoIssues);
    }

    [Fact]
    public void Example_TaggedForm()
    {
        var fontData = File.ReadAllBytes(TestHarness.RepositoryPaths.Fonts / "noto-sans" / "NotoSans-Regular.subset.ttf");

        #region Pdf_TaggedForm
        var font = PdfFont.Load(fontData);
        var document = new PdfDocument { PdfUAConformance = PdfUAConformance.PdfUA1, Language = "en-US" };
        document.Information.Title = "Report";
        var root = document.StructureTree.AddElement("Document");
        var heading = root.AddElement("H1");
        var paragraph = root.AddElement("P");
        var page = document.Pages.Add(PdfSize.A4);

        // A translucent group with a heading and a paragraph, painted once on the page
        var form = document.CreateForm(new PdfRectangle(0, 0, 300, 100), matrix: null, new PdfTransparencyGroup { Isolated = true });
        form.CreateContentBuilder(page)
            .BeginStructureElement(heading).DrawText("Title", font, 24, 10, 60).EndMarkedContent()
            .BeginStructureElement(paragraph).DrawText("Text", font, 12, 10, 20).EndMarkedContent();

        page.CreateContentBuilder()
            .SetGraphicsState(new PdfExtGState { FillAlpha = 0.5 })
            .DrawForm(form);

        var pdf = document.ToByteArray();
        #endregion

        var read = PdfDocument.Open(pdf);
        Assert.True(PdfAccessibilityInspector.Inspect(read).HasNoIssues);
        var kid = Assert.IsType<PdfDictionary>(read.StructureTree.Elements[0].Children[1].Dictionary[PdfName.Create("K")]);
        var content = Assert.IsType<PdfStream>(kid.GetResolved(PdfName.Create("Stm")));
        Assert.True(content.Dictionary.ContainsKey(PdfName.Create("StructParents")));
        Assert.Equal("Title\nText", read.Pages[0].ExtractText());

        // The copy of a page is not tagged, its forms neither
        var target = new PdfDocument();
        target.Pages.Add(read.Pages[0]);
        var copy = PdfDocument.Open(target.ToByteArray());
        Assert.False(copy.StructureTree.Exists);
        Assert.DoesNotContain("/StructParents", System.Text.Encoding.Latin1.GetString(target.ToByteArray()), StringComparison.Ordinal);

        // The marked content of the form is removed with its page
        read.Pages.Add(PdfSize.A4);
        read.Pages.RemoveAt(0);
        var removed = PdfDocument.Open(read.ToByteArray());
        Assert.All(removed.StructureTree.Elements[0].Children, element => Assert.True(element.Dictionary[PdfName.Create("K")] is null or PdfArray { Count: 0 }));
    }

    [Fact]
    public void AccessibilityIssuesInAFormAreReported()
    {
        var font = PdfFont.GetStandardFont(PdfStandardFont.Helvetica);
        var document = new PdfDocument();
        var root = document.StructureTree.AddElement("Document");
        var first = root.AddElement("P");
        var second = root.AddElement("P");
        var page = document.Pages.Add(PdfSize.A4);
        var form = document.CreateForm(new PdfRectangle(0, 0, 300, 100));
        form.CreateContentBuilder(page)
            .BeginStructureElement(second).DrawText("Second", font, 12, 10, 20).EndMarkedContent()
            .BeginStructureElement(first).DrawText("First", font, 12, 10, 60).EndMarkedContent()
            .DrawText("Untagged", font, 12, 10, 80);
        page.CreateContentBuilder().DrawForm(form);

        var issues = PdfAccessibilityInspector.Inspect(PdfDocument.Open(document.ToByteArray())).Issues.Select(issue => issue.Kind).ToList();

        Assert.Contains(PdfAccessibilityIssueKind.ReadingOrder, issues);
        Assert.Contains(PdfAccessibilityIssueKind.UntaggedContent, issues);
        var other = new PdfDocument().Pages.Add(PdfSize.A4);
        Assert.Throws<ArgumentException>(() => form.CreateContentBuilder(other));
        Assert.Throws<InvalidOperationException>(() => form.CreateContentBuilder().BeginStructureElement(first));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void AccessibilityOfAFormWithoutStructureElement(bool isArtifact)
    {
        var document = new PdfDocument();
        document.StructureTree.AddElement("Document");
        var page = document.Pages.Add(PdfSize.A4);
        var form = document.CreateForm(new PdfRectangle(0, 0, 300, 100));
        var content = form.CreateContentBuilder(page);
        if (isArtifact)
        {
            content.BeginArtifact(PdfArtifactType.Background);
        }

        content.Rectangle(new PdfRectangle(0, 0, 10, 10)).Fill();
        if (isArtifact)
        {
            content.EndMarkedContent();
        }

        page.CreateContentBuilder().DrawForm(form);

        var issues = PdfAccessibilityInspector.Inspect(PdfDocument.Open(document.ToByteArray())).Issues.Select(issue => issue.Kind);

        Assert.Equal(!isArtifact, issues.Contains(PdfAccessibilityIssueKind.UntaggedContent));
    }

    [Fact]
    public void AccessibilityIssuesAreReported()
    {
        var font = PdfFont.GetStandardFont(PdfStandardFont.Helvetica);
        var document = new PdfDocument();
        var root = document.StructureTree.AddElement("Document");
        var paragraph = root.AddElement("P");
        var heading = root.AddElement("H3");
        var figure = root.AddElement("Figure");
        root.AddElement("Custom");
        var page = document.Pages.Add(PdfSize.A4);
        page.CreateContentBuilder()
            .BeginStructureElement(heading).DrawText("Heading", font, 24, 60, 760).EndMarkedContent()
            .BeginStructureElement(paragraph).DrawText("Text", font, 12, 60, 720).EndMarkedContent()
            .BeginStructureElement(figure).Rectangle(60, 600, 100, 100).Fill().EndMarkedContent()
            .DrawText("Untagged", font, 12, 60, 500);
        page.Annotations.AddLink(new PdfRectangle(10, 10, 50, 50), new Uri("https://www.meziantou.net/"));

        var read = PdfDocument.Open(document.ToByteArray());

        // The writer marks a document with a structure tree as tagged, and orders the annotations by the structure
        read.Catalog.Remove(PdfName.Create("MarkInfo"));
        read.Pages[0].Dictionary.Remove(PdfName.Create("Tabs"));
        var report = PdfAccessibilityInspector.Inspect(read);

        Assert.True(report.IsTagged);
        Assert.Equal(
            [
                PdfAccessibilityIssueKind.NotMarkedAsTagged,
                PdfAccessibilityIssueKind.MissingLanguage,
                PdfAccessibilityIssueKind.MissingTitle,
                PdfAccessibilityIssueKind.TitleNotDisplayed,
                PdfAccessibilityIssueKind.SkippedHeadingLevel,
                PdfAccessibilityIssueKind.MissingAlternateText,
                PdfAccessibilityIssueKind.UnknownStructureType,
                PdfAccessibilityIssueKind.UntaggedContent,
                PdfAccessibilityIssueKind.ReadingOrder,
                PdfAccessibilityIssueKind.UntaggedAnnotation,
                PdfAccessibilityIssueKind.MissingTabOrder,
            ],
            report.Issues.Select(issue => issue.Kind));
        Assert.Equal(0, report.Issues.Single(issue => issue.Kind == PdfAccessibilityIssueKind.UntaggedContent).PageIndex);
        Assert.Equal("Figure", report.Issues.Single(issue => issue.Kind == PdfAccessibilityIssueKind.MissingAlternateText).StructureType);
        Assert.Equal("Custom", report.Issues.Single(issue => issue.Kind == PdfAccessibilityIssueKind.UnknownStructureType).StructureType);

        var untagged = PdfAccessibilityInspector.Inspect(PdfDocument.Open(HandWrittenPdf.CreateSimple().ToArray()));
        Assert.False(untagged.IsTagged);
        Assert.Equal(PdfAccessibilityIssueKind.MissingStructureTree, untagged.Issues[0].Kind);
        Assert.DoesNotContain(PdfAccessibilityIssueKind.UntaggedContent, untagged.Issues.Select(issue => issue.Kind));
    }

    [Fact]
    public void OptimizerPlansAndApplies()
    {
        var source = new PdfDocument();
        source.Information.Title = "Draft";
        var sourcePage = source.Pages.Add(PdfSize.A5);
        sourcePage.CreateContentBuilder().DrawText("Hello", PdfFont.GetStandardFont(PdfStandardFont.Helvetica), 12, 50, 500);
        sourcePage.Annotations.AddNote(new PdfPoint(10, 10), "A comment");
        sourcePage.Annotations.AddLink(new PdfRectangle(10, 10, 50, 50), new Uri("https://www.meziantou.net/"));
        sourcePage.Dictionary[PdfName.Create("Thumb")] = source.Objects.Add(new PdfStream(new PdfDictionary(), "thumbnail"u8));
        source.Outlines.Add("Chapter", PdfDestination.Fit(sourcePage));
        source.EmbeddedFiles.Add("data.txt", "data"u8);
        source.Catalog[PdfName.Create("OpenAction")] = new PdfDictionary { [PdfNames.S] = PdfName.Create("JavaScript"), [PdfName.Create("JS")] = PdfString.FromText("app.alert(1)") };
        var file = source.ToByteArray();

        #region Pdf_OptimizeDocument
        var document = PdfDocument.Open(file);
        var plan = PdfOptimizer.CreatePlan(document, new PdfOptimizationOptions
        {
            RemoveMetadata = true,
            RemoveJavaScript = true,
            RemoveAttachments = true,
            RemovePageThumbnails = true,
            RemoveComments = true,
            RemoveBookmarks = true,
            PruneUnusedResources = true,
            PruneUnreachableObjects = true,
        });

        // Inspect the plan, and leave out what must be kept
        var json = plan.ToJson(indented: true);
        foreach (var action in plan.Actions.Where(action => action.Kind == PdfOptimizationActionKind.RemoveBookmarks))
        {
            action.IsEnabled = false;
        }

        var applied = PdfOptimizer.Apply(plan);
        var optimized = document.ToByteArray();
        #endregion

        Assert.Contains("\"kind\": \"RemoveComment\"", json, StringComparison.Ordinal);
        Assert.Equal(
            [
                PdfOptimizationActionKind.RemoveDocumentInformation,
                PdfOptimizationActionKind.RemoveJavaScript,
                PdfOptimizationActionKind.RemoveEmbeddedFiles,
                PdfOptimizationActionKind.RemovePageThumbnail,
                PdfOptimizationActionKind.RemoveComment,
                PdfOptimizationActionKind.PruneUnreachableObject,
            ],
            applied.Select(action => action.Kind));
        Assert.False(plan.HasSignatures);

        var read = PdfDocument.Open(optimized);
        Assert.Null(read.Information.Title);
        Assert.Empty(read.EmbeddedFiles);
        Assert.False(read.Catalog.ContainsKey(PdfName.Create("OpenAction")));
        Assert.False(read.Pages[0].Dictionary.ContainsKey(PdfName.Create("Thumb")));
        Assert.Equal(["Link"], read.Pages[0].Annotations.Select(annotation => annotation.Subtype));
        Assert.Equal(["Chapter"], read.Outlines.Select(item => item.Title));
        Assert.Equal("Hello", read.Pages[0].ExtractText());
    }

    [Fact]
    public void PruneUnreachableObjectsFollowsChainsOfReferences()
    {
        // The value of the objects 6 and 7 is a reference: the document follows it to the catalog and to the page tree
        var file = new HandWrittenPdf { Trailer = "<< /Size {size} /Root 6 0 R >>" }
            .Add(1, "<< /Type /Catalog /Pages 7 0 R >>")
            .Add(2, "<< /Type /Pages /Kids [3 0 R] /Count 1 >>")
            .Add(3, "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 612 792] /Resources << /Font << /F1 4 0 R >> >> /Contents 5 0 R >>")
            .Add(4, "<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica /Encoding /WinAnsiEncoding >>")
            .Add(5, HandWrittenPdf.Stream("BT /F1 12 Tf 72 720 Td (Hello) Tj ET"))
            .Add(6, "1 0 R")
            .Add(7, "2 0 R");
        var document = PdfDocument.Open(file.ToArray());
        Assert.Single(document.Pages);

        PdfOptimizer.Apply(PdfOptimizer.CreatePlan(document, new PdfOptimizationOptions { PruneUnreachableObjects = true }));

        var read = PdfDocument.Open(document.ToByteArray());
        Assert.False(read.IsRepaired);
        Assert.Equal("Hello", Assert.Single(read.Pages).ExtractText());
    }

    [Fact]
    public void ObjectGraphListsEachContainerOnceInTheOrderItIsReached()
    {
        var document = new PdfDocument();
        var value = new PdfDictionary();
        var reference = document.Objects.Add(value);
        var holders = new PdfArray();
        for (var i = 0; i < 20; i++)
        {
            // The value is reached a second time from the same container after it is reached from another one
            holders.Add(new PdfDictionary
            {
                [PdfName.Create("A")] = reference,
                [PdfName.Create("E")] = new PdfDictionary { [PdfName.Create("V")] = reference },
                [PdfName.Create("B")] = reference,
            });
        }

        var pair = new PdfDictionary { [PdfName.Create("V")] = reference };
        document.Catalog[PdfName.Create("Holders")] = holders;
        document.Catalog[PdfName.Create("Pair")] = new PdfArray(reference, pair, reference);

        var graph = Optimization.ObjectGraph.Build(document);

        var pairArray = (PdfArray)document.Catalog[PdfName.Create("Pair")]!;
        PdfObject[] expected =
        [
            pairArray,
            pair,
            .. Enumerable.Range(0, 20).Reverse().SelectMany(i =>
            {
                var holder = (PdfDictionary)holders[i];
                return new PdfObject[] { holder, holder[PdfName.Create("E")]! };
            }),
        ];
        var containers = graph.GetContainers(value);
        Assert.Equal(expected.Length, containers.Count);
        for (var i = 0; i < expected.Length; i++)
        {
            Assert.Same(expected[i], containers[i]);
        }

        Assert.Same(holders, Assert.Single(graph.GetContainers(holders[0])));
    }

    [Fact]
    public void OptimizerPrunesUnusedResources()
    {
        var document = new PdfDocument();
        var font = PdfFont.GetStandardFont(PdfStandardFont.Courier);
        var first = document.Pages.Add(PdfSize.A5);
        first.CreateContentBuilder().DrawText("One", font, 12, 10, 10);
        var second = document.Pages.Add(PdfSize.A5);
        second.CreateContentBuilder().DrawText("Two", font, 12, 10, 10);
        var fonts = (PdfDictionary)first.Resources!.GetResolved(PdfNames.Font)!;
        fonts[PdfName.Create("Unused")] = fonts.First().Value;
        var read = PdfDocument.Open(document.ToByteArray());

        var plan = PdfOptimizer.CreatePlan(read, new PdfOptimizationOptions { PruneUnusedResources = true });

        var action = Assert.Single(plan.Actions);
        Assert.Equal(PdfOptimizationActionKind.PruneUnusedResource, action.Kind);
        Assert.Equal("Unused", action.ResourceName);
        Assert.Equal(0, action.PageIndex);
        Assert.Single(PdfOptimizer.Apply(plan));
        Assert.Single((PdfDictionary)read.Pages[0].Resources!.GetResolved(PdfNames.Font)!);
        Assert.Equal("One", read.Pages[0].ExtractText());
    }

    [Fact]
    public void OptimizerFlattensOptionalContent()
    {
        var document = new PdfDocument();
        var hidden = document.Objects.Add(new PdfDictionary { [PdfNames.Type] = PdfName.Create("OCG"), [PdfNames.Name] = PdfString.FromText("Hidden") });
        var visible = document.Objects.Add(new PdfDictionary { [PdfNames.Type] = PdfName.Create("OCG"), [PdfNames.Name] = PdfString.FromText("Visible") });
        document.Catalog[PdfName.Create("OCProperties")] = new PdfDictionary
        {
            [PdfName.Create("OCGs")] = new PdfArray(hidden, visible),
            [PdfNames.D] = new PdfDictionary { [PdfName.Create("OFF")] = new PdfArray(hidden) },
        };
        var page = document.Pages.Add(new PdfSize(100, 100));
        page.CreateContentBuilder().AppendRawContent("/OC /H BDC 1 0 0 rg 0 0 50 100 re f EMC /OC /V BDC 0 0 1 rg 50 0 50 100 re f EMC"u8);
        page.Dictionary[PdfNames.Resources] = new PdfDictionary { [PdfNames.Properties] = new PdfDictionary { [PdfName.Create("H")] = hidden, [PdfName.Create("V")] = visible } };

        var applied = PdfOptimizer.Apply(PdfOptimizer.CreatePlan(document, new PdfOptimizationOptions { FlattenOptionalContent = true }));

        Assert.Equal([PdfOptimizationActionKind.FlattenOptionalContent, PdfOptimizationActionKind.RemoveOptionalContentProperties], applied.Select(action => action.Kind));
        var read = PdfDocument.Open(document.ToByteArray());
        var content = Encoding.Latin1.GetString(read.Pages[0].GetContentData());
        Assert.Contains("/OC BMC", content, StringComparison.Ordinal);
        Assert.Equal([new PdfPathElement(new PdfRectangle(50, 0, 100, 100), PdfPathPaint.Fill, "0 0 1 rg", null)], PdfPageElements.Create(read.Pages[0]).Paths);
        Assert.False(document.Catalog.ContainsKey(PdfName.Create("OCProperties")));
    }

    /// <summary>Creates a page of 100 x 100 points, all red, unless something of the hidden layer /H or of the visible layer /V changes it.</summary>
    /// <param name="content">The content of the page, before which a gray background is painted.</param>
    /// <param name="resources">The entries of the resources. The objects 10 (/H) and 11 (/V) are the groups.</param>
    /// <param name="objects">The other objects, from 20.</param>
    private static PdfDocument CreateLayeredPage(string content, string resources, params string[] objects)
    {
        var file = new HandWrittenPdf()
            .Add(1, "<< /Type /Catalog /Pages 2 0 R /OCProperties << /OCGs [10 0 R 11 0 R] /D << /OFF [10 0 R] >> >> >>")
            .Add(2, "<< /Type /Pages /Kids [3 0 R] /Count 1 >>")
            .Add(3, "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 100 100] /Contents 4 0 R /Resources << /Properties << /H 10 0 R /V 11 0 R >> " + resources + " >> >>")
            .Add(4, HandWrittenPdf.Stream("0.5 g 0 0 100 100 re f " + content))
            .Add(10, "<< /Type /OCG /Name (Hidden) >>")
            .Add(11, "<< /Type /OCG /Name (Visible) >>");
        for (var i = 0; i < objects.Length; i++)
        {
            file.Add(20 + i, objects[i]);
        }

        return PdfDocument.Open(file.ToArray());
    }

    private static string Form(string content, string entries = "/Resources << /Properties << /H 10 0 R /V 11 0 R >> >>") => HandWrittenPdf.Stream(content, " /Type /XObject /Subtype /Form /BBox [0 0 100 100] " + entries);

    public static TheoryData<string, string, string, string[], bool> LayeredPages() => new()
    {
        { "soft mask", "/GS1 gs 1 0 0 rg 0 0 100 100 re f", "/ExtGState << /GS1 << /SMask << /S /Luminosity /G 20 0 R >> >> >>", [Form("/OC /H BDC 1 g 0 0 100 100 re f EMC /OC /V BDC 1 g 0 0 20 20 re f EMC", "/Group << /S /Transparency /CS /DeviceGray >> /Resources << /Properties << /H 10 0 R /V 11 0 R >> >>")], true },

        { "form of a soft mask", "/GS1 gs 1 0 0 rg 0 0 100 100 re f", "/ExtGState << /GS1 << /SMask << /S /Alpha /G 20 0 R >> >> >>", [Form("/Fm Do 0 0 20 20 re f", "/Group << /S /Transparency >> /Resources << /XObject << /Fm 21 0 R >> >>"), Form("0 0 100 100 re f", "/OC 10 0 R")], true },
        { "type 3 font", "1 0 0 rg BT /F1 100 Tf 0 0 Td (a) Tj ET", "/Font << /F1 20 0 R >>", ["<< /Type /Font /Subtype /Type3 /FontBBox [0 0 1 1] /FontMatrix [1 0 0 1 0 0] /FirstChar 97 /LastChar 97 /Widths [1] /Encoding << /Differences [97 /a] >> /CharProcs << /a 21 0 R >> /Resources << /Properties << /H 10 0 R >> >> >>", HandWrittenPdf.Stream("1 0 d0 /OC /H BDC 0 0 1 1 re f EMC 0 0 0.2 0.2 re f")], true },
        { "membership", "/OC /M BDC 1 0 0 rg 0 0 50 100 re f EMC /OC /N BDC 1 0 0 rg 50 0 50 100 re f EMC", "/Properties << /M << /Type /OCMD /OCGs [11 0 R] /VE [/Not 11 0 R] >> /N << /Type /OCMD /OCGs [10 0 R] /VE [/Not 10 0 R] >> >>", [], true },

        // The renderer paints the group of a soft mask whatever its own optional content, and the form is hidden elsewhere
        { "group in a hidden layer", "/Fm Do /GS1 gs 1 0 0 rg 0 0 100 100 re f", "/XObject << /Fm 20 0 R >> /ExtGState << /GS1 << /SMask << /S /Alpha /G 20 0 R >> >> >>", [Form("0 0 1 rg 0 0 40 40 re f", "/OC 10 0 R /Group << /S /Transparency >>")], false },
    };

    [Theory]
    [MemberData(nameof(LayeredPages))]
    public void FlatteningOptionalContentDoesNotChangeTheRendering(string name, string content, string resources, string[] objects, bool isFlat)
    {
        _ = name;
        var document = CreateLayeredPage(content, resources, objects);
        var expected = Render(document);

        PdfOptimizer.Apply(PdfOptimizer.CreatePlan(document, new PdfOptimizationOptions { FlattenOptionalContent = true, PruneUnusedResources = true, PruneUnreachableObjects = true }));
        var read = PdfDocument.Open(document.ToByteArray());

        Assert.Equal(expected, Render(read));
        Assert.Equal(!isFlat, read.Catalog.ContainsKey(PdfName.Create("OCProperties")));

        // The page has content that the layers do not hide, and content that they do
        Assert.HasCountGreaterThan(1, expected.Distinct());

        static byte[] Render(PdfDocument document)
        {
            using var image = document.Pages[0].Render();
            var pixels = new byte[image.Width * image.Height * 4];
            image.Frames[0].CopyPixelBytesTo(pixels);
            return pixels;
        }
    }

    [Fact]
    public void FlatteningOptionalContentUsesTheResourcesOfThePageForTheContentsWithoutResources()
    {
        var document = CreateLayeredPage(
            "/GS1 gs /Fm Do",
            "/ExtGState << /GS1 << /SMask << /S /Alpha /G 20 0 R >> >> >> /XObject << /Fm 21 0 R >>",
            Form("/OC /H BDC 0 0 100 100 re f EMC 0 0 20 20 re f", "/Group << /S /Transparency >>"),
            Form("/OC /H BDC 0 0 100 100 re f EMC 0 0 30 30 re f", ""));
        PdfOptimizer.Apply(PdfOptimizer.CreatePlan(document, new PdfOptimizationOptions { FlattenOptionalContent = true }));

        Assert.False(document.Catalog.ContainsKey(PdfName.Create("OCProperties")));
        Assert.Equal(
            ["0 0 100 100 re n 0 0 20 20 re f", "0 0 100 100 re n 0 0 30 30 re f"],
            new[] { 20, 21 }.Select(number => NormalizeContent(((PdfStream)document.Objects.Resolve(document.Objects.GetReferences().Single(reference => reference.ObjectNumber == number))).GetDecodedData())));
    }

    [Fact]
    public void FlatteningOptionalContentReachesTheFormsNestedDeeply()
    {
        var objects = new string[60];
        for (var i = 0; i < objects.Length; i++)
        {
            objects[i] = i == objects.Length - 1
                ? Form("/OC /H BDC 1 0 0 rg 0 0 100 100 re f EMC")
                : Form("/Fm Do", string.Create(CultureInfo.InvariantCulture, $"/Resources << /XObject << /Fm {21 + i} 0 R >> >>"));
        }

        var document = CreateLayeredPage("/Fm Do", "/XObject << /Fm 20 0 R >>", objects);
        PdfOptimizer.Apply(PdfOptimizer.CreatePlan(document, new PdfOptimizationOptions { FlattenOptionalContent = true }));

        Assert.False(document.Catalog.ContainsKey(PdfName.Create("OCProperties")));
        Assert.DoesNotContain("BDC", Encoding.Latin1.GetString(document.ToByteArray(new PdfSaveOptions { CompressStreams = false })), StringComparison.Ordinal);
    }

    private static PdfDocument CreateDocumentWithHiddenLayer(string content)
    {
        var document = new PdfDocument();
        var hidden = document.Objects.Add(new PdfDictionary { [PdfNames.Type] = PdfName.Create("OCG"), [PdfNames.Name] = PdfString.FromText("Hidden") });
        document.Catalog[PdfName.Create("OCProperties")] = new PdfDictionary
        {
            [PdfName.Create("OCGs")] = new PdfArray(hidden),
            [PdfNames.D] = new PdfDictionary { [PdfName.Create("OFF")] = new PdfArray(hidden) },
        };
        var page = document.Pages.Add(new PdfSize(100, 100));
        page.CreateContentBuilder().AppendRawContent(Encoding.Latin1.GetBytes(content));
        page.Dictionary[PdfNames.Resources] = new PdfDictionary
        {
            [PdfNames.Properties] = new PdfDictionary { [PdfName.Create("H")] = hidden },
            [PdfNames.Font] = new PdfDictionary
            {
                [PdfName.Create("F1")] = new PdfDictionary { [PdfNames.Type] = PdfNames.Font, [PdfNames.Subtype] = PdfName.Create("Type1"), [PdfName.Create("BaseFont")] = PdfName.Create("Helvetica") },
            },
        };
        return PdfDocument.Open(document.ToByteArray());
    }

    [Fact]
    public void FlatteningOptionalContentKeepsTheStateChangesOfHiddenContent()
    {
        var document = CreateDocumentWithHiddenLayer("/OC /H BDC 1 0 0 1 50 0 cm 0 0 5 5 re f BT /F1 12 Tf 10 10 Td (Secret) ' ET EMC 0 0 10 10 re f BT /F1 12 Tf 10 50 Td /OC /H BDC (Hidden) Tj EMC 0 -14 Td (Visible) Tj ET");
        var before = PdfPageElements.Create(document.Pages[0]);

        var applied = PdfOptimizer.Apply(PdfOptimizer.CreatePlan(document, new PdfOptimizationOptions { FlattenOptionalContent = true }));

        Assert.Equal([PdfOptimizationActionKind.FlattenOptionalContent, PdfOptimizationActionKind.RemoveOptionalContentProperties], applied.Select(action => action.Kind));
        var read = PdfDocument.Open(document.ToByteArray());
        var after = PdfPageElements.Create(read.Pages[0]);
        Assert.Equal([new PdfPathElement(new PdfRectangle(50, 0, 60, 10), PdfPathPaint.Fill, null, null)], after.Paths);
        Assert.Equal("Visible", read.Pages[0].ExtractText().Trim());
        Assert.Equal(before.Text.Single(line => line.Text == "Visible").Bounds, after.Text.Single(line => line.Text == "Visible").Bounds);
        var content = Encoding.Latin1.GetString(read.Pages[0].GetContentData());
        Assert.DoesNotContain("Secret", content, StringComparison.Ordinal);
        Assert.DoesNotContain("Hidden", content, StringComparison.Ordinal);
    }

    [Fact]
    public void OptionalContentIsKeptWhenAPageIsNotFlattened()
    {
        // The visible text continues the hidden text on the same line: its position would change
        var continued = CreateDocumentWithHiddenLayer("BT /F1 12 Tf 10 50 Td /OC /H BDC (Hidden) Tj EMC (Visible) Tj ET");
        var applied = PdfOptimizer.Apply(PdfOptimizer.CreatePlan(continued, new PdfOptimizationOptions { FlattenOptionalContent = true }));
        Assert.Empty(applied);
        Assert.True(continued.Catalog.ContainsKey(PdfName.Create("OCProperties")));

        // A page whose flattening is disabled still refers to its groups
        var disabled = CreateDocumentWithHiddenLayer("/OC /H BDC 0 0 10 10 re f EMC");
        var plan = PdfOptimizer.CreatePlan(disabled, new PdfOptimizationOptions { FlattenOptionalContent = true });
        plan.Actions.Single(action => action.Kind == PdfOptimizationActionKind.FlattenOptionalContent).IsEnabled = false;
        Assert.Empty(PdfOptimizer.Apply(plan));
        Assert.True(disabled.Catalog.ContainsKey(PdfName.Create("OCProperties")));
    }

    [Fact]
    public void FlatteningOptionalContentRewritesAppearancesAndPatterns()
    {
        var document = CreateDocumentWithHiddenLayer("/Pattern cs /P1 scn 0 0 100 100 re f");
        var page = document.Pages[0];
        var hidden = ((PdfDictionary)page.Resources!.GetResolved(PdfNames.Properties)!)[PdfName.Create("H")]!;
        var cell = new PdfStream(
            new PdfDictionary
            {
                [PdfName.Create("PatternType")] = PdfInteger.Get(1),
                [PdfName.Create("PaintType")] = PdfInteger.Get(1),
                [PdfName.Create("TilingType")] = PdfInteger.Get(1),
                [PdfNames.BBox] = PdfArray.FromNumbers(0, 0, 10, 10),
                [PdfName.Create("XStep")] = PdfInteger.Get(10),
                [PdfName.Create("YStep")] = PdfInteger.Get(10),
                [PdfNames.Resources] = new PdfDictionary { [PdfNames.Properties] = new PdfDictionary { [PdfName.Create("H")] = hidden } },
            },
            "/OC /H BDC 1 0 0 rg 0 0 5 5 re f EMC"u8.ToArray());
        page.Resources[PdfNames.Pattern] = new PdfDictionary { [PdfName.Create("P1")] = document.Objects.Add(cell) };
        var appearance = new PdfStream(
            new PdfDictionary
            {
                [PdfNames.Type] = PdfNames.XObject,
                [PdfNames.Subtype] = PdfName.Create("Form"),
                [PdfNames.BBox] = PdfArray.FromNumbers(0, 0, 10, 10),
                [PdfNames.Resources] = new PdfDictionary { [PdfNames.Properties] = new PdfDictionary { [PdfName.Create("H")] = hidden } },
            },
            "/OC /H BDC 0 0 1 rg 0 0 10 10 re f EMC"u8.ToArray());
        var annotation = new PdfDictionary
        {
            [PdfNames.Type] = PdfName.Create("Annot"),
            [PdfNames.Subtype] = PdfName.Create("Square"),
            [PdfName.Create("Rect")] = PdfArray.FromNumbers(10, 10, 20, 20),
            [PdfName.Create("AP")] = new PdfDictionary { [PdfName.Create("N")] = document.Objects.Add(appearance) },
        };
        page.Dictionary[PdfName.Create("Annots")] = new PdfArray(document.Objects.Add(annotation));

        var applied = PdfOptimizer.Apply(PdfOptimizer.CreatePlan(document, new PdfOptimizationOptions { FlattenOptionalContent = true }));

        Assert.Contains(applied, action => action.Kind == PdfOptimizationActionKind.RemoveOptionalContentProperties);
        Assert.Equal("1 0 0 rg 0 0 5 5 re n", NormalizeContent(cell.GetDecodedData()));
        Assert.Equal("0 0 1 rg 0 0 10 10 re n", NormalizeContent(appearance.GetDecodedData()));
    }

    private static string NormalizeContent(ReadOnlyMemory<byte> content) => string.Join(' ', Encoding.Latin1.GetString(content.Span).Split((char[])[' ', '\n', '\r'], StringSplitOptions.RemoveEmptyEntries));

    [Fact]
    public void OptimizerKeepsTheResourcesOfTheContentsWithoutResources()
    {
        // The group of the soft mask, the cell of the pattern and the forms use the resources of the page
        var document = PdfDocument.Open(new HandWrittenPdf()
            .Add(1, "<< /Type /Catalog /Pages 2 0 R >>")
            .Add(2, "<< /Type /Pages /Kids [3 0 R] /Count 1 >>")
            .Add(3, "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 100 100] /Contents 4 0 R /Resources << /ExtGState << /GS1 << /SMask << /S /Luminosity /G 5 0 R >> >> /Unused << >> >> /XObject << /W 6 0 R /X 7 0 R /Y 6 0 R /Unused 6 0 R >> /Pattern << /P1 8 0 R >> >> >>")
            .Add(4, HandWrittenPdf.Stream("/GS1 gs /Pattern cs /P1 scn 0 0 100 100 re f"))
            .Add(5, Form("/X Do", "/Group << /S /Transparency /CS /DeviceGray >>"))
            .Add(6, Form("1 g 0 0 100 100 re f", ""))
            .Add(7, Form("/W Do", ""))
            .Add(8, HandWrittenPdf.Stream("/Y Do", " /PatternType 1 /PaintType 1 /TilingType 1 /BBox [0 0 10 10] /XStep 10 /YStep 10"))
            .ToArray());
        PdfOptimizer.Apply(PdfOptimizer.CreatePlan(document, new PdfOptimizationOptions { PruneUnusedResources = true }));

        var resources = document.Pages[0].Resources!;
        Assert.Equal(["W", "X", "Y"], resources.Get<PdfDictionary>(PdfNames.XObject)!.Keys.Select(key => key.Value));
        Assert.Equal(["GS1"], resources.Get<PdfDictionary>(PdfNames.ExtGState)!.Keys.Select(key => key.Value));
    }

    [Fact]
    public void OptimizerReadsEachNestedFormOnce()
    {
        // 10 ^ 40 paintings
        const int Depth = 40;
        var file = new HandWrittenPdf()
            .Add(1, "<< /Type /Catalog /Pages 2 0 R >>")
            .Add(2, "<< /Type /Pages /Kids [3 0 R] /Count 1 >>")
            .Add(3, "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 100 100] /Contents 4 0 R /Resources << /XObject << " + string.Join(' ', Enumerable.Range(0, Depth + 1).Select(i => string.Create(CultureInfo.InvariantCulture, $"/Fm{i} {10 + i} 0 R"))) + " >> >> >>")
            .Add(4, HandWrittenPdf.Stream("/Fm0 Do"));
        for (var i = 0; i <= Depth; i++)
        {
            // The last form is painted by none
            file.Add(10 + i, Form(i < Depth - 1 ? string.Concat(Enumerable.Repeat(string.Create(CultureInfo.InvariantCulture, $"/Fm{i + 1} Do "), 10)) : "0 0 1 1 re f", ""));
        }

        var plan = PdfOptimizer.CreatePlan(PdfDocument.Open(file.ToArray()), new PdfOptimizationOptions { PruneUnusedResources = true });

        Assert.Equal("Fm40", Assert.Single(plan.Actions).ResourceName);
    }

    [Fact]
    public void OptimizerRemovesTheScriptsOfRenditionsAndOfTheFieldsThatAreOnNoPage()
    {
        const string Script = "/S /JavaScript /JS (app.alert\\(1\\))";
        var document = PdfDocument.Open(new HandWrittenPdf()
            .Add(1, "<< /Type /Catalog /Pages 2 0 R /AcroForm << /Fields [5 0 R 6 0 R 8 0 R] /CO [5 0 R 9 0 R] >> >>")
            .Add(2, "<< /Type /Pages /Kids [3 0 R] /Count 1 >>")
            .Add(3, "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 100 100] /Annots [4 0 R 6 0 R] >>")
            .Add(4, "<< /Type /Annot /Subtype /Screen /Rect [0 0 10 10] /A << /S /Rendition /JS (app.alert\\(1\\)) >> >>")
            .Add(5, "<< /Type /Annot /Subtype /Widget /FT /Tx /T (merged) /Rect [0 0 10 10] /AA << /C << " + Script + " >> >> >>")
            .Add(6, "<< /Type /Annot /Subtype /Widget /FT /Tx /T (on a page) /Rect [0 0 10 10] /AA << /C << " + Script + " >> >> >>")
            .Add(7, "<< /Type /Annot /Subtype /Widget /Rect [0 0 10 10] /Parent 8 0 R /A << " + Script + " >> >>")
            .Add(8, "<< /FT /Btn /T (parent) /Kids [7 0 R] >>")
            .Add(9, "<< /FT /Tx /T (calculated) /AA << /C << " + Script + " >> >> >>")
            .ToArray());
        var plan = PdfOptimizer.CreatePlan(document, new PdfOptimizationOptions { RemoveJavaScript = true });

        Assert.Equal(
            [
                "Remove the JavaScript action /C of a Widget annotation of the page 1",
                "Remove the JavaScript action /C of the field calculated",
                "Remove the JavaScript action /C of the field merged",
                "Remove the JavaScript action of a Screen annotation of the page 1",
                "Remove the JavaScript action of a widget that is on no page",
            ],
            plan.Actions.Select(action => action.Description).Order(StringComparer.Ordinal));
        Assert.HasCount(5, PdfOptimizer.Apply(plan));
        var saved = Encoding.Latin1.GetString(document.ToByteArray(new PdfSaveOptions { CompressStreams = false }));
        Assert.DoesNotContain("app.alert", saved, StringComparison.Ordinal);
        Assert.Contains("(merged)", saved, StringComparison.Ordinal);
    }

    [Fact]
    public void OptimizerKeepsTheResourcesOfType3FontsSelectedByAGraphicsState()
    {
        var document = new PdfDocument();
        var page = document.Pages.Add(PdfSize.A5);
        page.CreateContentBuilder().AppendRawContent("/GS1 gs BT 10 10 Td (a) Tj ET"u8);
        var glyph = document.Objects.Add(new PdfStream(new PdfDictionary(), "10 0 d0 /Im1 Do"u8.ToArray()));
        var font = document.Objects.Add(new PdfDictionary
        {
            [PdfNames.Type] = PdfNames.Font,
            [PdfNames.Subtype] = PdfName.Create("Type3"),
            [PdfName.Create("FontBBox")] = PdfArray.FromNumbers(0, 0, 10, 10),
            [PdfName.Create("FontMatrix")] = PdfArray.FromNumbers(0.1, 0, 0, 0.1, 0, 0),
            [PdfName.Create("CharProcs")] = new PdfDictionary { [PdfName.Create("a")] = glyph },
            [PdfName.Create("Encoding")] = new PdfDictionary { [PdfName.Create("Differences")] = new PdfArray(PdfInteger.Get(97), PdfName.Create("a")) },
            [PdfName.Create("FirstChar")] = PdfInteger.Get(97),
            [PdfName.Create("LastChar")] = PdfInteger.Get(97),
            [PdfName.Create("Widths")] = PdfArray.FromNumbers(10),
        });
        page.Dictionary[PdfNames.Resources] = new PdfDictionary
        {
            [PdfNames.ExtGState] = new PdfDictionary { [PdfName.Create("GS1")] = new PdfDictionary { [PdfNames.Font] = new PdfArray(font, PdfInteger.Get(12)) } },
            [PdfNames.XObject] = new PdfDictionary { [PdfName.Create("Im1")] = document.Objects.Add(new PdfStream(new PdfDictionary { [PdfNames.Subtype] = PdfName.Create("Form"), [PdfNames.BBox] = PdfArray.FromNumbers(0, 0, 1, 1) }, [])) },
        };
        var read = PdfDocument.Open(document.ToByteArray());

        var plan = PdfOptimizer.CreatePlan(read, new PdfOptimizationOptions { PruneUnusedResources = true });

        Assert.Empty(plan.Actions);
    }

    [Theory]
    [InlineData("/Name1 Do", "XObject")]
    [InlineData("1 [2] /Name1 Do", "XObject")]
    [InlineData("/Name1 [1 2] Do", "")]
    [InlineData("/Pattern cs 0.5 /Name1 scn", "Pattern")]
    [InlineData("/Pattern CS /Name1 [/Name1] SCN", "")]
    [InlineData("/Span << /ActualText (a) /Name1 /Name1 >> BDC EMC", "")]
    [InlineData("/OC /Name1 BDC EMC", "Properties")]
    [InlineData("[/A] /Name1 (b) DP", "Properties")]
    [InlineData("/Name1 BDC EMC", "")]
    [InlineData("BI /W 1 /H 1 /BPC 8 /CS /Name1 ID x EI", "ColorSpace")]
    [InlineData("BI /W 1 /H 1 /BPC 8 /ColorSpace /Name1 ID x EI", "ColorSpace")]
    [InlineData("1 BI /W 1 /H 1 /BPC 8 /CS /Name1 ID x EI", "")]
    [InlineData("/Name1 12 Tf", "Font")]
    [InlineData("/Name1 [1] (a) 12 Tf", "Font")]
    [InlineData("1 2 /Name1 12 Tf", "")]
    [InlineData("[/Name1] 12 Tf", "")]
    [InlineData("/Name1 1 gs /N#61me1 cs /Name1 sh", "ExtGState ColorSpace Shading")]
    [InlineData("1 /Name1 gs (a) /Name1 cs << >> /Name1 sh", "")]
    [InlineData("Tf Do gs cs scn sh BDC", "")]
    public void OptimizerReadsTheOperandsThatNameResources(string content, string usedCategories)
    {
        string[] categories = ["Font", "XObject", "ExtGState", "ColorSpace", "Pattern", "Shading", "Properties"];
        var document = new PdfDocument();
        var page = document.Pages.Add(PdfSize.A5);
        page.CreateContentBuilder().AppendRawContent(Encoding.ASCII.GetBytes(content));
        var resources = new PdfDictionary();
        foreach (var category in categories)
        {
            resources[PdfName.Create(category)] = new PdfDictionary { [PdfName.Create("Name1")] = new PdfDictionary() };
        }

        page.Dictionary[PdfNames.Resources] = resources;
        var read = PdfDocument.Open(document.ToByteArray());

        PdfOptimizer.Apply(PdfOptimizer.CreatePlan(read, new PdfOptimizationOptions { PruneUnusedResources = true }));

        var kept = categories.Where(category => read.Pages[0].Resources!.Get<PdfDictionary>(PdfName.Create(category))?.ContainsKey(PdfName.Create("Name1")) is true);
        Assert.Equal(usedCategories.Split(' ', StringSplitOptions.RemoveEmptyEntries).Order(StringComparer.Ordinal), kept.Order(StringComparer.Ordinal));
    }

    [Fact]
    public void OptimizerKeepsTheDefaultColorSpaces()
    {
        var document = new PdfDocument();
        var page = document.Pages.Add(PdfSize.A5);
        page.CreateContentBuilder().SetFillRgb(1, 0, 0).Rectangle(0, 0, 10, 10).Fill();
        page.Resources![PdfNames.ColorSpace] = new PdfDictionary
        {
            [PdfName.Create("DefaultRGB")] = new PdfArray(PdfName.Create("CalRGB"), new PdfDictionary { [PdfName.Create("WhitePoint")] = PdfArray.FromNumbers(0.9505, 1, 1.089) }),
            [PdfName.Create("Unused")] = PdfName.Create("DeviceGray"),
        };
        var read = PdfDocument.Open(document.ToByteArray());

        var applied = PdfOptimizer.Apply(PdfOptimizer.CreatePlan(read, new PdfOptimizationOptions { PruneUnusedResources = true }));

        Assert.Equal("Unused", Assert.Single(applied).ResourceName);
        Assert.Equal([PdfName.Create("DefaultRGB")], ((PdfDictionary)read.Pages[0].Resources!.GetResolved(PdfNames.ColorSpace)!).Keys);
    }

    [Fact]
    public void OptimizerDownsamplesImages()
    {
        using var image = new Image<Rgba32>(400, 200);
        var document = new PdfDocument();
        var page = document.Pages.Add(PdfSize.A4);

        // 400 pixels on 100 points: 288 pixels per inch
        page.CreateContentBuilder().DrawImage(PdfImage.FromImage(image), 10, 10, 100, 50);
        var read = PdfDocument.Open(document.ToByteArray());

        // The image is transparent: it has a soft mask
        var plan = PdfOptimizer.CreatePlan(read, new PdfOptimizationOptions { MaxImageResolution = 144 });
        Assert.Equal([PdfOptimizationActionKind.DownsampleImage, PdfOptimizationActionKind.DownsampleImage], plan.Actions.Select(action => action.Kind));
        PdfOptimizer.Apply(plan);

        var resampled = Assert.Single(PdfDocument.Open(read.ToByteArray()).Pages[0].GetImages());
        Assert.Equal(200, resampled.Width);
        Assert.Equal(100, resampled.Height);
        Assert.Equal(200, resampled.SoftMask!.Dictionary.GetInteger(PdfNames.Width));
        Assert.Equal(100, resampled.SoftMask.Dictionary.GetInteger(PdfNames.Height));
        Assert.Empty(PdfOptimizer.CreatePlan(read, new PdfOptimizationOptions { MaxImageResolution = 144 }).Actions);
    }

    /// <summary>Creates a page with a red image of 200 x 200 pixels on 72 x 72 points (200 pixels per inch), whose soft mask has 600 x 600 pixels: opaque on its left half.</summary>
    private static PdfDocument CreateImageWithSharpMask(string maskEntries = "", int pixelsOfTheMask = 600)
    {
        var mask = string.Concat(Enumerable.Repeat(new string('\u00FF', pixelsOfTheMask / 2) + new string('\0', pixelsOfTheMask / 2), pixelsOfTheMask));
        var file = new HandWrittenPdf()
            .Add(1, "<< /Type /Catalog /Pages 2 0 R >>")
            .Add(2, "<< /Type /Pages /Kids [3 0 R] /Count 1 >>")
            .Add(3, "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 72 72] /Resources << /XObject << /Im1 5 0 R >> >> /Contents 4 0 R >>")
            .Add(4, HandWrittenPdf.Stream("q 72 0 0 72 0 0 cm /Im1 Do Q"))
            .Add(5, HandWrittenPdf.Stream(string.Concat(Enumerable.Repeat("\u00FF\0\0", 200 * 200)), " /Type /XObject /Subtype /Image /Width 200 /Height 200 /ColorSpace /DeviceRGB /BitsPerComponent 8 /SMask 6 0 R"))
            .Add(6, HandWrittenPdf.Stream(mask, string.Create(CultureInfo.InvariantCulture, $" /Type /XObject /Subtype /Image /Width {pixelsOfTheMask} /Height {pixelsOfTheMask} /ColorSpace /DeviceGray /BitsPerComponent 8 {maskEntries}")));
        return PdfDocument.Open(file.ToArray());
    }

    [Theory]
    [InlineData(150.0, null, 150, 150)]
    [InlineData(150.0, 300.0, 150, 300)]
    [InlineData(150.0, 1200.0, 150, 600)]
    [InlineData(300.0, null, 200, 300)]
    [InlineData(null, 300.0, 200, 300)]
    public void OptimizerDownsamplesAnImageAndItsSoftMaskSeparately(double? imageResolution, double? maskResolution, int imageWidth, int maskWidth)
    {
        var document = CreateImageWithSharpMask();
        var plan = PdfOptimizer.CreatePlan(document, new PdfOptimizationOptions { MaxImageResolution = imageResolution, MaxMaskResolution = maskResolution });

        var expected = new List<string>();
        if (imageWidth != 200)
        {
            expected.Add("Resample the image 5 from 200 to 150 ppi (200 x 200 to 150 x 150 pixels)");
        }

        if (maskWidth != 600)
        {
            expected.Add(string.Create(CultureInfo.InvariantCulture, $"Resample the soft mask 6 of the image 5 from 600 to {maskWidth} ppi (600 x 600 to {maskWidth} x {maskWidth} pixels)"));
        }

        Assert.Equal(expected, plan.Actions.Select(action => action.Description));
        Assert.HasCount(expected.Count, PdfOptimizer.Apply(plan));

        var image = Assert.Single(PdfDocument.Open(document.ToByteArray()).Pages[0].GetImages());
        Assert.Equal(imageWidth, image.Width);
        Assert.Equal(maskWidth, image.SoftMask!.Dictionary.GetInteger(PdfNames.Width));
        using var pixels = image.Decode()!;
        Assert.Equal(new Rgba32(255, 0, 0, 255), pixels.Frames[0][pixels.Width / 4, pixels.Height / 2]);
        Assert.Equal(0, pixels.Frames[0][pixels.Width * 3 / 4, pixels.Height / 2].A);

        Assert.Throws<ArgumentOutOfRangeException>(() => new PdfOptimizationOptions { MaxMaskResolution = 0 });
    }

    [Fact]
    public void OptimizerDownsamplesAnImageWithTheSoftMaskItIsBlendedWith()
    {
        // The samples of the image were blended with the matte color: the mask has the size of the image
        var document = CreateImageWithSharpMask("/Matte [0 0 0]", pixelsOfTheMask: 200);
        var plan = PdfOptimizer.CreatePlan(document, new PdfOptimizationOptions { MaxImageResolution = 150, MaxMaskResolution = 50 });

        Assert.Equal("Resample the image 5 and its soft mask 6 from 200 to 150 ppi (200 x 200 to 150 x 150 pixels)", Assert.Single(plan.Actions).Description);
        Assert.Single(PdfOptimizer.Apply(plan));
        var image = Assert.Single(document.Pages[0].GetImages());
        Assert.Equal(150, image.Width);
        Assert.Equal(150, image.SoftMask!.Dictionary.GetInteger(PdfNames.Width));
        Assert.False(image.SoftMask.Dictionary.ContainsKey(PdfName.Create("Matte")));
    }

    [Theory]
    [InlineData("/Decode [1 0]")]
    [InlineData("/Filter /RunLengthDecode")]
    public void OptimizerKeepsTheSoftMasksItCannotResample(string maskEntries)
    {
        var plan = PdfOptimizer.CreatePlan(CreateImageWithSharpMask(maskEntries), new PdfOptimizationOptions { MaxImageResolution = 150 });

        Assert.Equal("Resample the image 5 from 200 to 150 ppi (200 x 200 to 150 x 150 pixels)", Assert.Single(plan.Actions).Description);
    }

    [Fact]
    public void OptimizerDownsamplesASharedImageForItsLargestPlacement()
    {
        static PdfDocument Create(double width, double height)
        {
            using var image = new Image<Rgba32>(32, 32);
            var document = new PdfDocument();
            var pdfImage = PdfImage.FromImage(image);
            document.Pages.Add(PdfSize.A4).CreateContentBuilder().DrawImage(pdfImage, 10, 10, 1, 1);
            document.Pages.Add(PdfSize.A4).CreateContentBuilder().DrawImage(pdfImage, 10, 10, width, height);
            return PdfDocument.Open(document.ToByteArray());
        }

        // 23 pixels per inch in the large placement: below the resolution
        Assert.Empty(PdfOptimizer.CreatePlan(Create(100, 100), new PdfOptimizationOptions { MaxImageResolution = 144 }).Actions);

        // 288 pixels per inch in the large placement
        var document = Create(8, 8);
        PdfOptimizer.Apply(PdfOptimizer.CreatePlan(document, new PdfOptimizationOptions { MaxImageResolution = 144 }));
        Assert.Equal([(16, 16), (16, 16)], document.Pages.Select(page => page.GetImages()[0]).Select(image => (image.Width, image.Height)));

        // 288 pixels per inch horizontally, 23 vertically: each axis is reduced to what its placements need
        document = Create(8, 100);
        PdfOptimizer.Apply(PdfOptimizer.CreatePlan(document, new PdfOptimizationOptions { MaxImageResolution = 144 }));
        Assert.Equal([(16, 32), (16, 32)], document.Pages.Select(page => page.GetImages()[0]).Select(image => (image.Width, image.Height)));
    }

    [Theory]
    [InlineData("")]
    [InlineData("unreadable page")]
    [InlineData("annotation")]
    [InlineData("pattern")]
    public void OptimizerDownsamplesOnlyTheImagesWhosePlacementsAreKnown(string otherUse)
    {
        var page2 = otherUse switch
        {
            "unreadable page" => "/Resources << /XObject << /Im1 6 0 R >> >> /Contents 8 0 R",
            "annotation" => "/Annots [<< /Type /Annot /Subtype /Stamp /Rect [0 0 100 100] /AP << /N 9 0 R >> >>]",
            "pattern" => "/Resources << /Pattern << /P1 10 0 R >> >>",
            _ => "",
        };
        var file = new HandWrittenPdf()
            .Add(1, "<< /Type /Catalog /Pages 2 0 R >>")
            .Add(2, "<< /Type /Pages /Kids [3 0 R 4 0 R] /Count 2 /MediaBox [0 0 200 200] >>")
            .Add(3, "<< /Type /Page /Parent 2 0 R /Resources << /XObject << /Im1 6 0 R >> >> /Contents 5 0 R >>")
            .Add(4, $"<< /Type /Page /Parent 2 0 R {page2} >>")
            .Add(5, HandWrittenPdf.Stream("q 1 0 0 1 10 10 cm /Im1 Do Q"))
            .Add(6, HandWrittenPdf.Stream(new string('F', 32 * 32), " /Type /XObject /Subtype /Image /Width 32 /Height 32 /ColorSpace /DeviceGray /BitsPerComponent 8"))
            .Add(8, HandWrittenPdf.Stream("not flate data", " /Filter /FlateDecode"))
            .Add(9, HandWrittenPdf.Stream("q 100 0 0 100 0 0 cm /Im1 Do Q", " /Type /XObject /Subtype /Form /BBox [0 0 100 100] /Resources << /XObject << /Im1 6 0 R >> >>"))
            .Add(10, HandWrittenPdf.Stream("q 100 0 0 100 0 0 cm /Im1 Do Q", " /Type /Pattern /PatternType 1 /PaintType 1 /TilingType 1 /BBox [0 0 100 100] /XStep 100 /YStep 100 /Resources << /XObject << /Im1 6 0 R >> >>"));

        var plan = PdfOptimizer.CreatePlan(PdfDocument.Open(file.ToArray()), new PdfOptimizationOptions { MaxImageResolution = 144 });

        Assert.HasCount(otherUse.Length == 0 ? 1 : 0, plan.Actions);
    }

    [Fact]
    public void OptimizerKeepsTheTransparencyOfTheImagesItResamples()
    {
        using var image = new Image<Rgba32>(100, 100, new Rgba32(10, 20, 30, 255));
        image.Frames[0][99, 99] = new Rgba32(10, 20, 30, 0);
        var source = new PdfDocument();
        source.Pages.Add(PdfSize.A4).CreateContentBuilder().DrawImage(PdfImage.FromImage(image), 10, 10, 25, 25);
        var document = PdfDocument.Open(source.ToByteArray());

        PdfOptimizer.Apply(PdfOptimizer.CreatePlan(document, new PdfOptimizationOptions { MaxImageResolution = 144 }));

        using var decoded = Assert.Single(document.Pages[0].GetImages()).Decode();
        Assert.Equal(50, decoded!.Width);
        Assert.Equal(255, decoded.Frames[0][0, 0].A);
        Assert.NotEqual(255, decoded.Frames[0][49, 49].A);
    }

    [Fact]
    public void OptimizerRemovesTheEmbeddedFilesOfAllTheObjects()
    {
        // The file specification 6 is shared by the page, the catalog and a structure element; 8 is used by an action only
        var file = new HandWrittenPdf()
            .Add(1, "<< /Type /Catalog /Pages 2 0 R /AF [6 0 R] /Names << /EmbeddedFiles << /Names [(a) 6 0 R] >> >> /StructTreeRoot << /Type /StructTreeRoot /K 10 0 R >> >>")
            .Add(2, "<< /Type /Pages /Kids [3 0 R] /Count 1 >>")
            .Add(3, "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 200 200] /AF [6 0 R] /Resources << /Font << /AF 4 0 R /EF 4 0 R >> >> /Contents 5 0 R /Annots [<< /Subtype /Link /Rect [0 0 9 9] /A << /S /GoToR /D [0 /Fit] /F 8 0 R >> >> 11 0 R] >>")
            .Add(4, "<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica >>")
            .Add(5, HandWrittenPdf.Stream("BT /AF 12 Tf 10 10 Td (a) Tj /EF 12 Tf (b) Tj ET"))
            .Add(6, "<< /Type /Filespec /F (a) /EF << /F 7 0 R >> >>")
            .Add(7, HandWrittenPdf.Stream("payload1", " /Type /EmbeddedFile"))
            .Add(8, "<< /F (b) /EF << /UF 9 0 R >> /RF << /UF [(b) 9 0 R] >> >>")
            .Add(9, HandWrittenPdf.Stream("payload2", " /Type /EmbeddedFile"))
            .Add(10, "<< /Type /StructElem /S /P /P 1 0 R /AF 6 0 R >>")
            .Add(11, "<< /Type /Annot /Subtype /FileAttachment /Rect [0 0 9 9] /FS << /F (c) /EF << /F 12 0 R >> >> >>")
            .Add(12, HandWrittenPdf.Stream("payload3", " /Type /EmbeddedFile"));
        var document = PdfDocument.Open(file.ToArray());

        var plan = PdfOptimizer.CreatePlan(document, new PdfOptimizationOptions { RemoveAttachments = true });
        var applied = PdfOptimizer.Apply(plan);

        Assert.HasCount(plan.Actions.Count, applied);
        Assert.Contains(applied, action => action.PageIndex == 0 && action.Kind == PdfOptimizationActionKind.RemoveEmbeddedFiles);
        Assert.Contains(applied, action => action.ObjectNumber == 8);
        var saved = document.ToByteArray(new PdfSaveOptions { CompressStreams = false });
        Assert.DoesNotContain("payload", Encoding.Latin1.GetString(saved), StringComparison.Ordinal);
        var read = PdfDocument.Open(saved);
        Assert.Equal("ab", read.Pages[0].ExtractText());
        Assert.Equal(["Link"], read.Pages[0].Annotations.Select(annotation => annotation.Subtype));
        Assert.Empty(PdfOptimizer.CreatePlan(read, new PdfOptimizationOptions { RemoveAttachments = true }).Actions);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void OptimizerRemovesTheJavaScriptOfTheOutline(bool loadOutline)
    {
        var source = new PdfDocument();
        var page = source.Pages.Add(PdfSize.A4);
        var run = source.Outlines.Add("Run");
        run.Action = PdfAction.JavaScript("app.alert('remaining')");
        run.Children.Add("Nested").Action = PdfAction.JavaScript("app.alert('remaining')");
        source.Outlines.Add("Web").Action = PdfAction.Read(source, new PdfDictionary
        {
            [PdfNames.S] = PdfNames.URI,
            [PdfNames.URI] = PdfString.FromText("https://example.com/"),
            [PdfNames.Next] = PdfAction.JavaScript("app.alert('remaining')").Dictionary,
        });
        source.Outlines.Add("Page", PdfDestination.Fit(page));
        var document = PdfDocument.Open(source.ToByteArray());
        if (loadOutline)
        {
            Assert.HasCount(3, document.Outlines);
        }

        var plan = PdfOptimizer.CreatePlan(document, new PdfOptimizationOptions { RemoveJavaScript = true });
        Assert.Equal(loadOutline, document.LoadedOutlines is not null);
        Assert.HasCount(3, PdfOptimizer.Apply(plan));

        var saved = document.ToByteArray(new PdfSaveOptions { UseObjectStreams = false });
        Assert.DoesNotContain("remaining", Encoding.Latin1.GetString(saved), StringComparison.Ordinal);
        var read = PdfDocument.Open(saved);
        Assert.Equal(["Run", "Web", "Page"], read.Outlines.Select(item => item.Title));
        Assert.Null(read.Outlines[0].Action);
        Assert.Null(Assert.Single(read.Outlines[0].Children).Action);
        Assert.IsType<PdfUriAction>(read.Outlines[1].Action);
        Assert.NotNull(read.Outlines[2].Destination);
        Assert.Empty(PdfOptimizer.CreatePlan(read, new PdfOptimizationOptions { RemoveJavaScript = true }).Actions);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void OptimizerWalksTheActionsThatReferenceThemselvesOnce(bool withJavaScript)
    {
        // The open action is an array that contains itself twice at each level, and the action /Next of the page follows
        // itself: walking every path up to the maximum depth would take 2^64 steps
        var script = withJavaScript ? " << /S /JavaScript /JS (app.alert(1)) >>" : "";
        var file = new HandWrittenPdf()
            .Add(1, "<< /Type /Catalog /Pages 2 0 R /OpenAction 4 0 R >>")
            .Add(2, "<< /Type /Pages /Kids [3 0 R] /Count 1 >>")
            .Add(3, "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 200 200] /AA << /O 5 0 R >> >>")
            .Add(4, $"[4 0 R /F 4 0 R [4 0 R /Fit] 4 0 R [[4 0 R 4 0 R]{script}]]")
            .Add(5, $"<< /S /URI /URI (https://example.com/) /Next [5 0 R 5 0 R{script}] >>");
        var document = PdfDocument.Open(file.ToArray());

        var plan = PdfOptimizer.CreatePlan(document, new PdfOptimizationOptions { RemoveJavaScript = true });

        Assert.HasCount(withJavaScript ? 2 : 0, plan.Actions);
        PdfOptimizer.Apply(plan);
        var read = PdfDocument.Open(document.ToByteArray());
        Assert.Empty(PdfOptimizer.CreatePlan(read, new PdfOptimizationOptions { RemoveJavaScript = true }).Actions);
    }

    [Fact]
    public void OptimizerFindsTheJavaScriptOfASharedActionThroughItsShortestRoute()
    {
        // The open action reaches the shared action 100, which a script follows, directly and through a chain of 63 actions
        var file = new HandWrittenPdf()
            .Add(1, "<< /Type /Catalog /Pages 2 0 R /OpenAction [100 0 R 10 0 R] >>")
            .Add(2, "<< /Type /Pages /Kids [3 0 R] /Count 1 >>")
            .Add(3, "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 200 200] >>");
        for (var i = 0; i < 63; i++)
        {
            var next = i == 62 ? 100 : 11 + i;
            file.Add(10 + i, $"<< /S /URI /URI (https://example.com/) /Next {next.ToString(CultureInfo.InvariantCulture)} 0 R >>");
        }

        file.Add(100, "<< /S /URI /URI (https://example.com/) /Next << /S /JavaScript /JS (app.alert(1)) >> >>");
        var document = PdfDocument.Open(file.ToArray());

        var plan = PdfOptimizer.CreatePlan(document, new PdfOptimizationOptions { RemoveJavaScript = true });

        Assert.Equal(PdfOptimizationActionKind.RemoveJavaScript, Assert.Single(plan.Actions).Kind);
    }

    [Fact]
    public void OptimizerRemovesTheJavaScriptAtTheEndOfALongChainOfActions()
    {
        // The two chains share their end: the script runs after 5,000 actions
        const int Count = 5000;
        var file = new HandWrittenPdf()
            .Add(1, "<< /Type /Catalog /Pages 2 0 R /OpenAction 10 0 R >>")
            .Add(2, "<< /Type /Pages /Kids [3 0 R] /Count 1 >>")
            .Add(3, "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 200 200] /AA << /O 100 0 R /C 4 0 R >> >>")
            .Add(4, "<< /S /Named /N /NextPage /Next << /S /Named /N /PrevPage >> >>");
        for (var i = 0; i < Count; i++)
        {
            file.Add(10 + i, string.Create(CultureInfo.InvariantCulture, $"<< /S /Named /N /NextPage /Next {11 + i} 0 R >>"));
        }

        file.Add(10 + Count, "<< /S /JavaScript /JS (app.alert\\(1\\)) >>");
        var document = PdfDocument.Open(file.ToArray());

        var plan = PdfOptimizer.CreatePlan(document, new PdfOptimizationOptions { RemoveJavaScript = true });

        Assert.Equal(["Remove the JavaScript action /O of the page 1", "Remove the JavaScript open action of the document"], plan.Actions.Select(action => action.Description).Order(StringComparer.Ordinal));
        PdfOptimizer.Apply(plan);
        var saved = Encoding.Latin1.GetString(document.ToByteArray(new PdfSaveOptions { UseObjectStreams = false, CompressStreams = false }));
        Assert.DoesNotContain("app.alert", saved, StringComparison.Ordinal);
        Assert.Contains("PrevPage", saved, StringComparison.Ordinal);
    }

    [Fact]
    public void OptimizerRemovesTheJavaScriptOfThePresentationsTheTemplatesAndTheArtworks()
    {
        const string Script = "<< /S /JavaScript /JS (app.alert\\(1\\)) >>";
        const string Named = "<< /S /Named /N /NextPage >>";
        var document = PdfDocument.Open(new HandWrittenPdf()
            .Add(1, "<< /Type /Catalog /Pages 2 0 R /Names << /Templates << /Names [(Template) 6 0 R] >> >> >>")
            .Add(2, "<< /Type /Pages /Kids [3 0 R] /Count 1 >>")
            .Add(3, "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 100 100] /PresSteps 4 0 R /Annots [8 0 R 10 0 R] >>")
            .Add(4, $"<< /Type /NavNode /NA {Script} /PA {Named} /Next 5 0 R >>")
            .Add(5, $"<< /Type /NavNode /NA {Named} /PA {Script} /Prev 4 0 R >>")
            .Add(6, $"<< /Type /Template /MediaBox [0 0 100 100] /AA << /O {Script} /C {Named} >> /Annots [7 0 R] >>")
            .Add(7, $"<< /Type /Annot /Subtype /Link /Rect [0 0 10 10] /A {Script} >>")
            .Add(8, "<< /Type /Annot /Subtype /3D /Rect [0 0 10 10] /3DD 9 0 R >>")
            .Add(9, HandWrittenPdf.Stream("U3D", " /Type /3D /Subtype /U3D /OnInstantiate 11 0 R"))
            .Add(10, "<< /Type /Annot /Subtype /RichMedia /Rect [0 0 10 10] /RichMediaSettings << /Activation << /Condition /PO /Scripts [12 0 R] >> >> /RichMediaContent << /Assets << /Names [(model.u3d) 13 0 R] >> >> >>")
            .Add(11, HandWrittenPdf.Stream("app.alert(1)"))
            .Add(12, "<< /Type /Filespec /F (script.js) /EF << /F 11 0 R >> >>")
            .Add(13, "<< /Type /Filespec /F (model.u3d) /EF << /F 9 0 R >> >>")
            .ToArray());
        var plan = PdfOptimizer.CreatePlan(document, new PdfOptimizationOptions { RemoveJavaScript = true });

        Assert.Equal(
            [
                "Remove the JavaScript action /NA of a navigation node",
                "Remove the JavaScript action /O of a template page",
                "Remove the JavaScript action /PA of a navigation node",
                "Remove the JavaScript action of the object 7",
                "Remove the script of the 3D artwork of the object 9",
                "Remove the scripts of the rich media of the object 10",
            ],
            plan.Actions.Select(action => action.Description).Order(StringComparer.Ordinal));
        Assert.HasCount(6, PdfOptimizer.Apply(plan));
        var saved = Encoding.Latin1.GetString(document.ToByteArray(new PdfSaveOptions { UseObjectStreams = false, CompressStreams = false }));
        Assert.DoesNotContain("app.alert", saved, StringComparison.Ordinal);
        Assert.Contains("model.u3d", saved, StringComparison.Ordinal);
        Assert.HasCount(4, saved.Split("/NextPage"));
    }

    [Theory]
    [InlineData("/S /URI /URI (javascript:app.alert\\(1\\))")]
    [InlineData("/S /URI /URI ( \\001JAVA\\nScript\\t:app.alert\\(1\\))")]
    [InlineData("/S /URI /URI (\\030javascript:app.alert\\(1\\))")]
    [InlineData("/S /URI /URI <FEFF006A006100760061007300630072006900700074003A0031>")]
    [InlineData("/S /SubmitForm /F (javascript:app.alert\\(1\\))")]
    [InlineData("/S /SubmitForm /F << /FS /URL /F (javascript:app.alert\\(1\\)) >>")]
    [InlineData("/S /GoToR /F << /F (a.pdf) /UF (javascript:app.alert\\(1\\)) >>")]
    [InlineData("/S /URI /URI (https://example.com/) /Next << /S /URI /URI (javascript:app.alert\\(1\\)) >>")]
    public void OptimizerRemovesTheActionsWithAJavaScriptAddress(string action)
    {
        var document = OpenWithActions(action, "/S /URI /URI (https://example.com/javascript:kept)");

        var plan = PdfOptimizer.CreatePlan(document, new PdfOptimizationOptions { RemoveJavaScript = true });

        Assert.Equal("Remove the JavaScript action of a Link annotation of the page 1", Assert.Single(plan.Actions).Description);
        Assert.HasCount(1, PdfOptimizer.Apply(plan));
        var annotations = PdfDocument.Open(document.ToByteArray()).Pages[0].Annotations;
        Assert.HasCount(2, annotations);
        Assert.False(annotations[0].Dictionary.ContainsKey(PdfNames.A));
        Assert.Equal("https://example.com/javascript:kept", annotations[1].Dictionary.Get<PdfDictionary>(PdfNames.A)!.GetText(PdfNames.URI));
    }

    [Fact]
    public void OptimizerRemovesTheJavaScriptBaseAddress()
    {
        var document = OpenWithActions("/S /URI /URI (alert\\(1\\))", "/S /URI /URI (page.html)", "/URI << /Base (javascript:) >>");

        Assert.HasCount(1, PdfOptimizer.Apply(PdfOptimizer.CreatePlan(document, new PdfOptimizationOptions { RemoveJavaScript = true })));

        var read = PdfDocument.Open(document.ToByteArray());
        Assert.False(read.Catalog.Get<PdfDictionary>(PdfNames.URI)!.ContainsKey(PdfName.Create("Base")));
        Assert.True(read.Pages[0].Annotations[0].Dictionary.ContainsKey(PdfNames.A));
    }

    // Some viewers read the dictionary of a stream where a dictionary is expected
    [Theory]
    [InlineData("/AA 6 0 R", "", "", "/WC {script}")]
    [InlineData("", "/AA 6 0 R", "", "/O {script}")]
    [InlineData("", "", "/AA 6 0 R", "/E {script}")]
    [InlineData("", "", "/A 6 0 R", "/S /JavaScript /JS (app.alert\\(1\\))")]
    [InlineData("", "", "/AA << /E 6 0 R >>", "/S /JavaScript /JS (app.alert\\(1\\))")]
    [InlineData("/OpenAction 6 0 R", "", "", "/S /JavaScript /JS (app.alert\\(1\\))")]
    [InlineData("/OpenAction [6 0 R]", "", "", "/S /JavaScript /JS (app.alert\\(1\\))")]
    [InlineData("/OpenAction << /S /Named /N /NextPage /Next 6 0 R >>", "", "", "/S /JavaScript /JS (app.alert\\(1\\))")]
    [InlineData("/OpenAction 6 0 R", "", "", "/S /Named /N /NextPage /Next [{script}]")]
    [InlineData("/Names 6 0 R", "", "", "/JavaScript << /Names [(a) {script}] >>")]
    [InlineData("/AcroForm 6 0 R", "", "", "/Fields [<< /T (field) /AA << /K {script} >> >>]")]
    [InlineData("/AcroForm << /Fields [6 0 R] >>", "", "", "/T (field) /AA << /K {script} >>")]
    [InlineData("/Outlines 6 0 R", "", "", "/First << /Title (item) /A {script} >>")]
    [InlineData("/Outlines << /First 6 0 R >>", "", "", "/Title (item) /A {script}")]
    [InlineData("/Outlines << /First << /Title (item) /A 6 0 R >> >>", "", "", "/S /JavaScript /JS (app.alert\\(1\\))")]
    [InlineData("/Outlines << /First << /Title (item) /A 6 0 R >> >>", "", "", "/S /Named /N /NextPage /Next {script}")]
    [InlineData("/URI 6 0 R", "", "", "/Base (javascript:app.alert\\(1\\))")]
    [InlineData("", "", "/A << /S /SubmitForm /F 6 0 R >>", "/FS /URL /F (javascript:app.alert\\(1\\))")]
    [InlineData("", "", "/RichMediaSettings 6 0 R", "/Activation << /Scripts [(app.alert\\(1\\))] >>")]
    [InlineData("", "", "/RichMediaSettings << /Activation 6 0 R >>", "/Scripts [(app.alert\\(1\\))]")]
    [InlineData("", "/PresSteps << /Type /NavNode /NA 6 0 R >>", "", "/S /JavaScript /JS (app.alert\\(1\\))")]
    [InlineData("", "", "/AA [<< /D {script} >> 6 0 R [<< /U {script} >>] << /X << /S /Named /N /NextPage >> >>]", "/E {script}")]
    public void OptimizerRemovesTheJavaScriptOfTheStreamsUsedAsDictionaries(string catalogEntries, string pageEntries, string widgetEntries, string streamEntries)
    {
        static string AddScript(string value) => value.Replace("{script}", "<< /S /JavaScript /JS (app.alert\\(1\\)) >>", StringComparison.Ordinal);
        var document = PdfDocument.Open(new HandWrittenPdf()
            .Add(1, $"<< /Type /Catalog /Pages 2 0 R {AddScript(catalogEntries)} >>")
            .Add(2, "<< /Type /Pages /Kids [3 0 R] /Count 1 >>")
            .Add(3, $"<< /Type /Page /Parent 2 0 R /MediaBox [0 0 100 100] /Annots [4 0 R] {AddScript(pageEntries)} >>")
            .Add(4, $"<< /Type /Annot /Subtype /Widget /Rect [0 0 10 10] {AddScript(widgetEntries)} >>")
            .Add(6, HandWrittenPdf.Stream("data", " " + AddScript(streamEntries)))
            .ToArray());

        var options = new PdfOptimizationOptions { RemoveJavaScript = true };
        var plan = PdfOptimizer.CreatePlan(document, options);

        Assert.NotEmpty(plan.Actions);
        Assert.HasCount(plan.Actions.Count, PdfOptimizer.Apply(plan));
        var saved = document.ToByteArray(new PdfSaveOptions { UseObjectStreams = false, CompressStreams = false });
        Assert.DoesNotContain("app.alert", Encoding.Latin1.GetString(saved), StringComparison.Ordinal);
        Assert.Empty(PdfOptimizer.CreatePlan(PdfDocument.Open(saved), options).Actions);
        if (widgetEntries.Contains("/NextPage", StringComparison.Ordinal))
        {
            Assert.Contains("/NextPage", Encoding.Latin1.GetString(saved), StringComparison.Ordinal);
        }
    }

    [Theory]
    [InlineData("", "/F << /Type /Filespec /F (a) /EF 6 0 R >>", "")]
    [InlineData("", "/F << /UF (a) /EF 6 0 R >>", "")]
    [InlineData("", "/F << /EF 6 0 R >>", "/Type /EmbeddedFile")]
    [InlineData("", "/F << /Type /Filespec /F (a) /EF 7 0 R >>", "")]
    [InlineData("", "/F 8 0 R", "")]
    [InlineData("/Names 9 0 R", "", "")]
    [InlineData("/PieceInfo << /AF 8 0 R >>", "", "")]
    [InlineData("/PieceInfo << /AF [8 0 R] >>", "", "")]
    public void OptimizerRemovesTheEmbeddedFilesOfTheStreamsUsedAsDictionaries(string catalogEntries, string actionEntries, string dataEntries)
    {
        var document = PdfDocument.Open(new HandWrittenPdf()
            .Add(1, $"<< /Type /Catalog /Pages 2 0 R {catalogEntries} >>")
            .Add(2, "<< /Type /Pages /Kids [3 0 R] /Count 1 >>")
            .Add(3, $"<< /Type /Page /Parent 2 0 R /MediaBox [0 0 100 100] /AA << /O << /S /GoToE {actionEntries} >> >> /Resources << /XObject << /EF 10 0 R /F 10 0 R >> >> /Contents 11 0 R >>")
            .Add(6, HandWrittenPdf.Stream("payload", " " + dataEntries))
            .Add(7, HandWrittenPdf.Stream("data", " /F 6 0 R"))
            .Add(8, HandWrittenPdf.Stream("data", " /Type /Filespec /F (a) /EF << /F 6 0 R >>"))
            .Add(9, HandWrittenPdf.Stream("data", " /EmbeddedFiles << /Names [(a) << /Type /Filespec /F (a) /EF << /F 6 0 R >> >>] >>"))
            .Add(10, HandWrittenPdf.Stream("0 0 5 5 re f", " /Type /XObject /Subtype /Form /BBox [0 0 10 10]"))
            .Add(11, HandWrittenPdf.Stream("/EF Do"))
            .ToArray());

        var options = new PdfOptimizationOptions { RemoveAttachments = true };
        var plan = PdfOptimizer.CreatePlan(document, options);

        Assert.NotEmpty(plan.Actions);
        Assert.HasCount(plan.Actions.Count, PdfOptimizer.Apply(plan));
        var saved = document.ToByteArray(new PdfSaveOptions { UseObjectStreams = false, CompressStreams = false });
        var text = Encoding.Latin1.GetString(saved);
        Assert.DoesNotContain("payload", text, StringComparison.Ordinal);
        Assert.Contains("0 0 5 5 re f", text, StringComparison.Ordinal);
        Assert.Empty(PdfOptimizer.CreatePlan(PdfDocument.Open(saved), options).Actions);
    }

    private static PdfDocument OpenWithActions(string firstAction, string secondAction, string catalogEntries = "")
    {
        return PdfDocument.Open(new HandWrittenPdf()
            .Add(1, $"<< /Type /Catalog /Pages 2 0 R {catalogEntries} >>")
            .Add(2, "<< /Type /Pages /Kids [3 0 R] /Count 1 >>")
            .Add(3, "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 100 100] /Annots [4 0 R 5 0 R] >>")
            .Add(4, $"<< /Type /Annot /Subtype /Link /Rect [0 0 10 10] /A << {firstAction} >> >>")
            .Add(5, $"<< /Type /Annot /Subtype /Link /Rect [0 0 10 10] /A << {secondAction} >> >>")
            .ToArray());
    }

    [Fact]
    public void OptimizerRemovesTheAdditionalActionsOfAnItemOfTheOutline()
    {
        // The item of the outline is also a template page
        var document = PdfDocument.Open(new HandWrittenPdf()
            .Add(1, "<< /Type /Catalog /Pages 2 0 R /Outlines 4 0 R >>")
            .Add(2, "<< /Type /Pages /Kids [3 0 R] /Count 1 >>")
            .Add(3, "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 100 100] >>")
            .Add(4, "<< /First 5 0 R /Last 5 0 R /Count 1 >>")
            .Add(5, "<< /Type /Template /Title (Item) /Parent 4 0 R /A << /S /JavaScript /JS (app.alert\\(1\\)) >> /AA << /O << /S /JavaScript /JS (app.alert\\(1\\)) >> >> >>")
            .ToArray());
        var plan = PdfOptimizer.CreatePlan(document, new PdfOptimizationOptions { RemoveJavaScript = true });

        Assert.HasCount(2, plan.Actions);
        Assert.HasCount(2, PdfOptimizer.Apply(plan));
        Assert.DoesNotContain("app.alert", Encoding.Latin1.GetString(document.ToByteArray(new PdfSaveOptions { UseObjectStreams = false, CompressStreams = false })), StringComparison.Ordinal);
    }

    [Fact]
    public void OptimizerRemovesTheJavaScriptSetOnTheOutlineSinceItWasRead()
    {
        var source = new PdfDocument();
        source.Pages.Add(PdfSize.A4);
        source.Outlines.Add("First");
        var document = PdfDocument.Open(source.ToByteArray());
        document.Outlines[0].Action = PdfAction.JavaScript("app.alert(1)");
        document.Outlines.Add("Second").Action = PdfAction.JavaScript("app.alert(2)");

        Assert.HasCount(2, PdfOptimizer.Apply(PdfOptimizer.CreatePlan(document, new PdfOptimizationOptions { RemoveJavaScript = true })));

        Assert.All(PdfDocument.Open(document.ToByteArray()).Outlines, item => Assert.Null(item.Action));
    }

    [Fact]
    public void PruneUnreachableObjectsKeepsTheItemsOfALongOutline()
    {
        var source = new PdfDocument();
        source.Pages.Add(PdfSize.A4);
        for (var i = 0; i < 2000; i++)
        {
            source.Outlines.Add(i.ToString(CultureInfo.InvariantCulture));
        }

        var document = PdfDocument.Open(source.ToByteArray());
        PdfOptimizer.Apply(PdfOptimizer.CreatePlan(document, new PdfOptimizationOptions { PruneUnreachableObjects = true }));

        Assert.HasCount(2000, PdfDocument.Open(document.ToByteArray()).Outlines);
    }

    [Fact]
    public void OptimizerCompressesStreams()
    {
        var source = new PdfDocument();
        source.Pages.Add(PdfSize.A5).CreateContentBuilder().DrawText(new string('a', 200), PdfFont.GetStandardFont(PdfStandardFont.Courier), 8, 10, 10);
        var document = PdfDocument.Open(source.ToByteArray(new PdfSaveOptions { CompressStreams = false }));

        var applied = PdfOptimizer.Apply(PdfOptimizer.CreatePlan(document, new PdfOptimizationOptions { CompressStreams = true }));

        Assert.Equal(PdfOptimizationActionKind.CompressStream, Assert.Single(applied).Kind);
        var content = (PdfStream)document.Pages[0].Dictionary.GetResolved(PdfNames.Contents)!;
        Assert.Equal([PdfNames.FlateDecode], content.Filters);
        Assert.Equal(new string('a', 200), document.Pages[0].ExtractText());
    }

    [Fact]
    public void OptimizerRefusesToInvalidateSignatures()
    {
        var document = new PdfDocument();
        var page = document.Pages.Add(PdfSize.A5);
        var field = document.Form.AddSignatureField(page, "signature", new PdfRectangle(10, 10, 100, 50));
        field.Dictionary[PdfName.Create("V")] = new PdfDictionary();
        document.Information.Title = "Signed";

        var plan = PdfOptimizer.CreatePlan(document, new PdfOptimizationOptions { RemoveMetadata = true });

        Assert.True(plan.HasSignatures);
        Assert.True(plan.InvalidatesSignatures);
        Assert.Throws<InvalidOperationException>(() => PdfOptimizer.Apply(plan));
        plan.Actions[0].IsEnabled = false;
        Assert.False(plan.InvalidatesSignatures);
        Assert.Empty(PdfOptimizer.Apply(plan));

        var allowed = PdfOptimizer.CreatePlan(document, new PdfOptimizationOptions { RemoveMetadata = true, AllowSignatureInvalidation = true });
        Assert.Single(PdfOptimizer.Apply(allowed));
    }

    [Fact]
    public void NormalizerGivesTheSameBytesForTheSameDocument()
    {
        var firstFile = CreateNormalizerInput("00112233", "20260101000000Z", "2026-01-01T00:00:00Z", "IIJUVL", "1.0").ToArray();
        var secondFile = CreateNormalizerInput("445566778899", "20260202111213+10'30", "2026-02-02T11:12:13+10:30", "QWERTY", "1.10.2").ToArray();
        Assert.NotEqual(PdfDocument.Open(firstFile).ToByteArray(), PdfDocument.Open(secondFile).ToByteArray());

        #region Pdf_NormalizeDocument
        var first = PdfDocument.Open(firstFile);
        var changes = PdfNormalizer.Normalize(first); // what was removed or replaced, such as /ID and /CreationDate
        var firstBytes = first.ToByteArray();

        // The same document, generated later: it has other dates and identifiers
        var second = PdfDocument.Open(secondFile);
        PdfNormalizer.Normalize(second);
        var secondBytes = second.ToByteArray();
        Assert.Equal(firstBytes, secondBytes);
        #endregion

        Assert.Equal(
            [
                (PdfNormalizationChangeKind.Date, "/CreationDate", 3),
                (PdfNormalizationChangeKind.FileIdentifier, "/ID", 1),
                (PdfNormalizationChangeKind.Date, "/LastModified", 1),
                (PdfNormalizationChangeKind.Date, "/M", 1),
                (PdfNormalizationChangeKind.Date, "/ModDate", 2),
                (PdfNormalizationChangeKind.Producer, "/Producer", 1),
                (PdfNormalizationChangeKind.FontSubsetTag, "IIJUVL", 1),
                (PdfNormalizationChangeKind.Date, "dc:date", 1),
                (PdfNormalizationChangeKind.Producer, "pdf:Producer", 1),
                (PdfNormalizationChangeKind.XmpIdentifier, "rdf:about", 1),
                (PdfNormalizationChangeKind.XmpIdentifier, "stEvt:instanceID", 1),
                (PdfNormalizationChangeKind.Date, "stEvt:when", 1),
                (PdfNormalizationChangeKind.XmpIdentifier, "stRef:documentID", 1),
                (PdfNormalizationChangeKind.Producer, "x:xmptk", 1),
                (PdfNormalizationChangeKind.Date, "xmp:CreateDate", 1),
                (PdfNormalizationChangeKind.XmpIdentifier, "xmpMM:InstanceID", 1),
            ],
            changes.GroupBy(change => (change.Kind, change.Name)).Select(group => (group.Key.Kind, group.Key.Name, group.Count())).OrderBy(change => change.Name, StringComparer.Ordinal));
        Assert.All(changes, change => Assert.Equal(change.Description, change.ToString()));

        // The other values are kept
        var read = PdfDocument.Open(firstBytes);
        Assert.False(read.IsRepaired);
        Assert.Equal("Invoice", read.Information.Title);
        Assert.Null(read.Information.CreationDate);
        Assert.Null(read.Information.Producer);
        Assert.Equal("Hello", read.Pages[0].ExtractText());
        Assert.Equal("AAAAAA+Custom", read.Pages[0].Dictionary.Get<PdfDictionary>(PdfNames.Resources)!.Get<PdfDictionary>(PdfNames.Font)!.Get<PdfDictionary>(PdfName.Create("F1"))!.GetName(PdfNames.BaseFont)!.Value);
        var xmp = Encoding.UTF8.GetString(read.GetXmpMetadata()!);
        Assert.Contains("<dc:format>application/pdf</dc:format>", xmp, StringComparison.Ordinal);
        Assert.Contains("stEvt:action=\"saved\"", xmp, StringComparison.Ordinal);
        Assert.DoesNotContain("2026", xmp, StringComparison.Ordinal);

        // Only the identifier, a hash of the content, is left
        Assert.Equal([PdfNormalizationChangeKind.FileIdentifier], PdfNormalizer.Normalize(read).Select(change => change.Kind));
        Assert.Equal(firstBytes, read.ToByteArray());
    }

    [Fact]
    public void NormalizerKeepsTheTagsOfDifferentSubsetsDistinct()
    {
        var document = PdfDocument.Open(new HandWrittenPdf()
            .Add(1, "<< /Type /Catalog /Pages 2 0 R >>")
            .Add(2, "<< /Type /Pages /Kids [3 0 R] /Count 1 >>")
            .Add(3, "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 612 792] /Resources << /Font << /F1 4 0 R /F2 6 0 R /F3 7 0 R /F4 8 0 R >> >> >>")
            .Add(4, "<< /Type /Font /Subtype /Type1 /BaseFont /ZZZZZZ+Custom >>")
            .Add(6, "<< /Type /Font /Subtype /Type1 /BaseFont /AAAAAA+Custom >>")
            .Add(7, "<< /Type /Font /Subtype /Type1 /BaseFont /abcdef+Custom >>")
            .Add(8, "<< /Type /Font /Subtype /Type1 /BaseFont /ZZZZZZ+Other >>")
            .ToArray());

        PdfNormalizer.Normalize(document);

        var fonts = document.Pages[0].Dictionary.Get<PdfDictionary>(PdfNames.Resources)!.Get<PdfDictionary>(PdfNames.Font)!;
        string GetName(string key) => fonts.Get<PdfDictionary>(PdfName.Create(key))!.GetName(PdfNames.BaseFont)!.Value;
        Assert.Equal("abcdef+Custom", GetName("F3"));
        Assert.Equal(GetName("F1")[..6], GetName("F4")[..6]);
        Assert.Equal(["AAAAAA+Custom", "AAAAAB+Custom"], new[] { GetName("F1"), GetName("F2") }.Order(StringComparer.Ordinal));
    }

    [Fact]
    public void NormalizerWritesTheXmpMetadataTheSameWay()
    {
        static byte[] Normalize(string packet, out IReadOnlyList<PdfNormalizationChange> changes)
        {
            var document = new PdfDocument();
            document.Pages.Add(PdfSize.A4);
            document.SetXmpMetadata(Encoding.UTF8.GetBytes(packet));
            changes = PdfNormalizer.Normalize(document);
            return document.ToByteArray();
        }

        const string Compact = "<x:xmpmeta xmlns:x=\"adobe:ns:meta/\"><rdf:RDF xmlns:rdf=\"http://www.w3.org/1999/02/22-rdf-syntax-ns#\"><rdf:Description rdf:about=\"\" xmlns:a=\"urn:a\"><a:b>c</a:b></rdf:Description></rdf:RDF></x:xmpmeta>";
        var compact = Normalize("<?xpacket begin=\"\" id=\"W5M0MpCehiHzreSzNTczkc9d\"?>" + Compact + "<?xpacket end=\"r\"?>", out var changes);
        Assert.Equal([PdfNormalizationChangeKind.XmpSerialization], changes.Select(change => change.Kind));
        Assert.Equal(compact, Normalize(Compact.Replace("><", ">\r\n    <", StringComparison.Ordinal) + "      ", out _));

        // The data that is not an XMP packet is kept
        foreach (var data in new[] { "not XML", "<x:xmpmeta", "<a><xmp:CreateDate xmlns:xmp=\"http://ns.adobe.com/xap/1.0/\">2026</xmp:CreateDate></a>", Compact.Replace("a:b>", "xmlns:b>", StringComparison.Ordinal) })
        {
            var document = new PdfDocument();
            document.SetXmpMetadata(Encoding.UTF8.GetBytes(data));
            Assert.Empty(PdfNormalizer.Normalize(document));
            Assert.Equal(data, Encoding.UTF8.GetString(document.GetXmpMetadata()!));

            // Updating the metadata replaces a packet that is not well-formed
            document.UpdateXmpMetadata();
            Assert.NotEqual(data, Encoding.UTF8.GetString(document.GetXmpMetadata()!));
        }
    }

    [Fact]
    public void NormalizerRefusesEncryptedAndSignedDocuments()
    {
        var encrypted = new PdfDocument { Encryption = new PdfEncryption("user", "owner") };
        encrypted.Pages.Add(PdfSize.A4);
        Assert.Throws<InvalidOperationException>(() => PdfNormalizer.Normalize(encrypted));
        var read = PdfDocument.Open(encrypted.ToByteArray(), new PdfReadOptions { Password = "user" });
        Assert.Throws<InvalidOperationException>(() => PdfNormalizer.Normalize(read));
        read.Encryption = null;
        PdfNormalizer.Normalize(read);
        Assert.Single(PdfDocument.Open(read.ToByteArray()).Pages);

        var signed = CreateSanitizerInput("/AcroForm << /Fields [6 0 R] /SigFlags 3 >>", "")
            .Add(6, "<< /FT /Sig /T (Signature) /V 7 0 R >>")
            .Add(7, "<< /Type /Sig /Filter /Adobe.PPKLite /SubFilter /ETSI.CAdES.detached /ByteRange [0 0 0 0] /Contents <00> /M (D:20260101000000Z) >>");
        signed.Trailer = "<< /Size {size} /Root 1 0 R /ID [<00> <00>] >>";
        var document = PdfDocument.Open(signed.ToArray());
        Assert.Throws<InvalidOperationException>(() => PdfNormalizer.Normalize(document));
        Assert.True(document.Trailer.ContainsKey(PdfNames.ID));

        // The date of the signature is not one of the file
        Assert.Equal([PdfNormalizationChangeKind.FileIdentifier], PdfNormalizer.Normalize(document, new PdfNormalizationOptions { AllowSignatureInvalidation = true }).Select(change => change.Kind));
    }

    [Fact]
    public void NormalizerChangesNothingInADocumentOfThisLibrary()
    {
        var document = new PdfDocument();
        document.Information.Title = "Invoice";
        document.Pages.Add(PdfSize.A4).CreateContentBuilder().DrawText("Hello", PdfFont.GetStandardFont(PdfStandardFont.Helvetica), 12, 50, 700);
        var expected = document.ToByteArray();

        Assert.Empty(PdfNormalizer.Normalize(document));
        Assert.Equal(expected, document.ToByteArray());
    }

    /// <summary>Creates the file a producer writes for one document, with the values that change each time.</summary>
    private static HandWrittenPdf CreateNormalizerInput(string id, string date, string xmpDate, string tag, string version)
    {
        var xmp = $"""
            <?xpacket begin="" id="W5M0MpCehiHzreSzNTczkc9d"?>
            <x:xmpmeta xmlns:x="adobe:ns:meta/" x:xmptk="Toolkit {version}">
            <rdf:RDF xmlns:rdf="http://www.w3.org/1999/02/22-rdf-syntax-ns#">
            <rdf:Description rdf:about="uuid:{id}" xmlns:xmp="http://ns.adobe.com/xap/1.0/" xmlns:pdf="http://ns.adobe.com/pdf/1.3/" xmlns:dc="http://purl.org/dc/elements/1.1/" xmlns:xmpMM="http://ns.adobe.com/xap/1.0/mm/" xmlns:stEvt="http://ns.adobe.com/xap/1.0/sType/ResourceEvent#" xmlns:stRef="http://ns.adobe.com/xap/1.0/sType/ResourceRef#" xmp:CreateDate="{xmpDate}">
            <pdf:Producer>Library {version}</pdf:Producer>
            <dc:format>application/pdf</dc:format>
            <dc:date><rdf:Seq><rdf:li>{xmpDate}</rdf:li></rdf:Seq></dc:date>
            <xmpMM:InstanceID>uuid:{id}</xmpMM:InstanceID>
            <xmpMM:DerivedFrom rdf:parseType="Resource"><stRef:documentID>uuid:{id}</stRef:documentID></xmpMM:DerivedFrom>
            <xmpMM:History><rdf:Seq><rdf:li stEvt:action="saved" stEvt:when="{xmpDate}" stEvt:instanceID="uuid:{id}"/></rdf:Seq></xmpMM:History>
            </rdf:Description></rdf:RDF></x:xmpmeta>
            <?xpacket end="w"?>
            """;
        var file = new HandWrittenPdf()
            .Add(1, "<< /Type /Catalog /Pages 2 0 R /Metadata 7 0 R /AF [9 0 R] >>")
            .Add(2, "<< /Type /Pages /Kids [3 0 R] /Count 1 >>")
            .Add(3, $"<< /Type /Page /Parent 2 0 R /MediaBox [0 0 612 792] /Resources << /Font << /F1 4 0 R >> >> /Contents 5 0 R /LastModified (D:{date}) /Annots [<< /Type /Annot /Subtype /Text /Rect [0 0 10 10] /M (D:{date}) /CreationDate (D:{date}) >>] >>")
            .Add(4, $"<< /Type /Font /Subtype /TrueType /BaseFont /{tag}+Custom /Encoding /WinAnsiEncoding /FontDescriptor 6 0 R >>")
            .Add(5, HandWrittenPdf.Stream("BT /F1 12 Tf 72 720 Td (Hello) Tj ET"))
            .Add(6, $"<< /Type /FontDescriptor /FontName /{tag}+Custom /Flags 32 >>")
            .Add(7, HandWrittenPdf.Stream(xmp, " /Type /Metadata /Subtype /XML"))
            .Add(8, $"<< /Title (Invoice) /Producer (Library {version}) /CreationDate (D:{date}) /ModDate (D:{date}) >>")
            .Add(9, "<< /Type /Filespec /F (data.txt) /EF << /F 10 0 R >> >>")
            .Add(10, HandWrittenPdf.Stream("data", $" /Type /EmbeddedFile /Params << /CreationDate (D:{date}) /ModDate (D:{date}) >>"));
        file.Trailer = $"<< /Size {{size}} /Root 1 0 R /Info 8 0 R /ID [<{id}> <{id}>] >>";
        return file;
    }

    [Fact]
    public void SanitizerRepairsHarmlessIssues()
    {
        var data = CreateSanitizerInput("/Outlines 9 0 R", "/CropBox [-10 -10 300 300]").ToArray();

        #region Pdf_SanitizeFile
        var result = PdfSaveSanitizer.Sanitize(data);
        var repaired = result.Output;
        #endregion

        Assert.Equal([PdfSanitizerRepairKind.DanglingOutlineRoot, PdfSanitizerRepairKind.CropBoxOutsideMediaBox], result.Repairs.Select(repair => repair.Kind));
        Assert.True(repaired.Span.StartsWith(data));
        var read = PdfDocument.Open(repaired);
        Assert.Equal(new PdfRectangle(0, 0, 300, 300), read.Pages[0].CropBox);
        Assert.False(read.Catalog.ContainsKey(PdfName.Create("Outlines")));

        // A file without issues is returned as it is
        var again = PdfSaveSanitizer.Sanitize(repaired);
        Assert.False(again.HasChanges);
        Assert.True(again.Output.Span.SequenceEqual(repaired.Span));
    }

    [Theory]
    [InlineData("[100 100 100 300]")]
    [InlineData("[700 700 800 800]")]
    public void SanitizerRemovesDegenerateCropBoxes(string cropBox)
    {
        var file = CreateSanitizerInput("/Outlines 9 0 R", "/CropBox " + cropBox).Add(9, "<< /Type /Outlines /Count 0 >>");

        var result = PdfSaveSanitizer.Sanitize(file.ToArray());

        Assert.Equal([PdfSanitizerRepairKind.EmptyOutlineRoot, PdfSanitizerRepairKind.DegenerateCropBox], result.Repairs.Select(repair => repair.Kind));
        Assert.Equal(new PdfRectangle(0, 0, 612, 792), PdfDocument.Open(result.Output).Pages[0].CropBox);
    }

    [Fact]
    public void SanitizerRefusesAFileWhoseObjectsAreFoundByScanning()
    {
        // The cross-reference entry of the page is wrong
        var file = Encoding.Latin1.GetString(CreateSanitizerInput("/Outlines 9 0 R", "").ToArray());
        var offset = file.IndexOf("3 0 obj", StringComparison.Ordinal).ToString("D10", CultureInfo.InvariantCulture);
        var damaged = Encoding.Latin1.GetBytes(file.Replace(offset + " 00000 n", "0000000001 00000 n", StringComparison.Ordinal));
        Assert.NotEqual(file, Encoding.Latin1.GetString(damaged));
        Assert.False(PdfDocument.Open(damaged).IsRepaired);
        Assert.Single(PdfDocument.Open(damaged).Pages);

        Assert.Throws<InvalidOperationException>(() => PdfSaveSanitizer.Sanitize(damaged));

        // Without anything to repair, the file is returned as it is
        var clean = Encoding.Latin1.GetBytes(Encoding.Latin1.GetString(damaged).Replace("/Outlines 9 0 R", "               ", StringComparison.Ordinal));
        Assert.False(PdfSaveSanitizer.Sanitize(clean).HasChanges);
    }

    [Fact]
    public void SanitizerKeepsACrossReferenceStreamWithoutEndstream()
    {
        // The data of the cross-reference stream ends at its /Length, before startxref: it does not run into the update
        var file = Encoding.Latin1.GetString(CreateSanitizerFileWithCrossReferenceStream());
        var xref = file.LastIndexOf("/XRef", StringComparison.Ordinal);
        var end = file.IndexOf("\nendstream\nendobj", xref, StringComparison.Ordinal);
        var damaged = Encoding.Latin1.GetBytes(string.Concat(file.AsSpan(0, end), file.AsSpan(end + "\nendstream\nendobj".Length)));
        var document = PdfDocument.Open(damaged);
        Assert.Single(document.Pages);
        Assert.False(document.Reader!.HasObjectsAffectedByAppendedBytes);

        var result = PdfSaveSanitizer.Sanitize(damaged);

        Assert.Equal([PdfSanitizerRepairKind.DanglingOutlineRoot], result.Repairs.Select(repair => repair.Kind));
        var read = PdfDocument.Open(result.Output);
        Assert.Single(read.Pages);
        Assert.False(read.Catalog.ContainsKey(PdfName.Create("Outlines")));
    }

    [Fact]
    public void SanitizerRefusesAFileWhoseCrossReferenceStreamReadsTheEndOfTheFile()
    {
        // The /Length of the cross-reference stream goes past the end of the file: its data ends at the endstream keyword,
        // which the bytes of an update can move
        var file = Encoding.Latin1.GetString(CreateSanitizerFileWithCrossReferenceStream());
        var xref = file.LastIndexOf("/XRef", StringComparison.Ordinal);
        var length = file.IndexOf("/Length ", file.LastIndexOf(" obj", xref, StringComparison.Ordinal), StringComparison.Ordinal) + "/Length ".Length;
        var digits = file.AsSpan(length).IndexOfAnyExceptInRange('0', '9');
        var damaged = Encoding.Latin1.GetBytes(string.Concat(file.AsSpan(0, length), "999999", file.AsSpan(length + digits)));
        Assert.Single(PdfDocument.Open(damaged).Pages);

        Assert.Throws<InvalidOperationException>(() => PdfSaveSanitizer.Sanitize(damaged));
    }

    private static byte[] CreateSanitizerFileWithCrossReferenceStream()
    {
        var document = new PdfDocument();
        document.Pages.Add(PdfSize.A4);
        document.Catalog[PdfName.Create("Outlines")] = PdfInteger.Get(1);
        return document.ToByteArray(new PdfSaveOptions { UseObjectStreams = true });
    }

    private static HandWrittenPdf CreateSanitizerInput(string catalogEntries, string pageEntries)
    {
        return new HandWrittenPdf()
            .Add(1, "<< /Type /Catalog /Pages 2 0 R " + catalogEntries + " >>")
            .Add(2, "<< /Type /Pages /Kids [3 0 R] /Count 1 >>")
            .Add(3, "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 612 792] " + pageEntries + " /Resources << /Font << /F1 4 0 R >> >> /Contents 5 0 R >>")
            .Add(4, "<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica /Encoding /WinAnsiEncoding >>")
            .Add(5, HandWrittenPdf.Stream("BT /F1 12 Tf 72 720 Td (Hello) Tj ET"));
    }

    private sealed class TestStream : Stream
    {
        private readonly (long Offset, byte[] Data)[] _segments;
        private readonly long _length;
        private readonly bool _seekable;
        private long _position;

        public TestStream(byte[] data, bool seekable)
        {
            _segments = [(0, data)];
            _length = data.Length;
            _seekable = seekable;
        }

        public TestStream((long Offset, byte[] Data)[] segments, long length)
        {
            _segments = segments;
            _length = length;
            _seekable = true;
        }

        public long BytesRead { get; private set; }

        public long Offset => _position;

        public override bool CanRead => true;

        public override bool CanSeek => _seekable;

        public override bool CanWrite => false;

        public override long Length => _seekable ? _length : throw new NotSupportedException();

        public override long Position
        {
            get => _seekable ? _position : throw new NotSupportedException();
            set => _position = value;
        }

        public override void Flush()
        {
        }

        public override int Read(byte[] buffer, int offset, int count) => Read(buffer.AsSpan(offset, count));

        public override int Read(Span<byte> buffer)
        {
            var count = (int)Math.Min(buffer.Length, Math.Max(0, _length - _position));
            buffer = buffer[..count];
            buffer.Clear();
            foreach (var (start, data) in _segments)
            {
                var from = Math.Max(start, _position);
                var to = Math.Min(start + data.Length, _position + count);
                if (from < to)
                {
                    data.AsSpan((int)(from - start), (int)(to - from)).CopyTo(buffer[(int)(from - _position)..]);
                }
            }

            _position += count;
            BytesRead += count;
            return count;
        }

        public override long Seek(long offset, SeekOrigin origin)
        {
            if (!_seekable)
                throw new NotSupportedException();

            _position = origin switch
            {
                SeekOrigin.Begin => offset,
                SeekOrigin.Current => _position + offset,
                _ => _length + offset,
            };
            return _position;
        }

        public override void SetLength(long value) => throw new NotSupportedException();

        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }

    private static PdfDocument OpenForPdfA(string content = "", string resources = "<< >>", string pageEntries = "", string catalogEntries = "", string? contentEntries = null, params string[] objects)
    {
        var file = new HandWrittenPdf { Header = "%PDF-1.4\n" }
            .Add(1, "<< /Type /Catalog /Pages 2 0 R " + catalogEntries + " >>")
            .Add(2, "<< /Type /Pages /Kids [3 0 R] /Count 1 >>")
            .Add(3, "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 100 100] /Resources " + resources + " /Contents 4 0 R " + pageEntries + " >>")
            .Add(4, HandWrittenPdf.Stream(content, contentEntries ?? ""));
        for (var i = 0; i < objects.Length; i++)
        {
            file.Add(5 + i, objects[i]);
        }

        return PdfDocument.Open(file.ToArray());
    }

    private static void AssertSamePixels(Image<Rgba32> expected, Image<Rgba32> actual)
    {
        Assert.Equal((expected.Width, expected.Height), (actual.Width, actual.Height));
        for (var y = 0; y < expected.Height; y++)
        {
            for (var x = 0; x < expected.Width; x++)
            {
                Assert.True(expected.Frames[0][x, y] == actual.Frames[0][x, y], $"The pixel ({x}, {y}) changed from {expected.Frames[0][x, y]} to {actual.Frames[0][x, y]}");
            }
        }
    }

    private static string GetPdfAErrors(PdfDocument document, PdfAConformance conformance)
    {
        document.PdfAConformance = conformance;
        try
        {
            _ = document.ToByteArray();
            return "";
        }
        catch (InvalidOperationException ex)
        {
            return ex.Message;
        }
    }

    [Theory]
    [InlineData("Form", "", "/Filter /LZWDecode", "LZWDecode")]
    [InlineData("Form", ";", "/Filter /BrotliDecode", "BrotliDecode")] // An empty Brotli stream
    [InlineData("Form", "", "/Ref << >>", "Ref")]
    [InlineData("Form", "", "/Subtype2 /PS", "Subtype2")]
    [InlineData("Form", "", "/OPI << >>", "OPI")]
    [InlineData("Form", "", "/F (file)", "external|The F entry|the F entry")]
    [InlineData("Image", "\0", "/Width 1 /Height 1 /BitsPerComponent 8 /ColorSpace /DeviceGray /Alternates []", "Alternates")]
    [InlineData("Image", "\0", "/Width 1 /Height 1 /BitsPerComponent 8 /ColorSpace /DeviceGray /OPI << >>", "OPI")]
    [InlineData("Image", "\0", "/Width 1 /Height 1 /BitsPerComponent 8 /ColorSpace /DeviceGray /Interpolate true", "Interpolate")]
    [InlineData("PS", "", "", "PostScript")]
    public void PdfAForbidsEntriesOfStreams(string subtype, string data, string entries, string expected)
    {
        foreach (var conformance in new[] { PdfAConformance.PdfA1B, PdfAConformance.PdfA2B, PdfAConformance.PdfA3B, PdfAConformance.PdfA4 })
        {
            var document = OpenForPdfA("", "<< /XObject << /X 5 0 R >> >>", objects: HandWrittenPdf.Stream(data, " /Type /XObject /Subtype /" + subtype + " /BBox [0 0 1 1] " + entries));
            Assert.Contains(expected.Split('|'), text => GetPdfAErrors(document, conformance).Contains(text, StringComparison.Ordinal));
        }

        if (expected.StartsWith("external", StringComparison.Ordinal))
            return;

        var converted = OpenForPdfA("", "<< /XObject << /X 5 0 R >> >>", objects: HandWrittenPdf.Stream(subtype == "Form" && entries.Contains("LZW", StringComparison.Ordinal) ? Encoding.Latin1.GetString(Meziantou.Framework.Pdf.Filters.LzwFilter.Encode([])) : data, " /Type /XObject /Subtype /" + subtype + " /BBox [0 0 1 1] " + entries));
        Assert.Empty(converted.ConvertToPdfA(PdfAConformance.PdfA2B).Violations);
    }

    [Theory]
    [InlineData("Polygon", false, true)]
    [InlineData("Caret", false, true)]
    [InlineData("FileAttachment", false, true)]
    [InlineData("Screen", false, false)]
    [InlineData("3D", false, false)]
    [InlineData("Custom", false, false)]
    [InlineData("Square", true, true)]
    [InlineData("Stamp", true, true)]
    public void PdfAAllowsSomeAnnotations(string subtype, bool allowedByPdfA1, bool allowedByPdfA2)
    {
        // The file attachments are annotations of PDF/A-4f only, among the levels of PDF/A-4
        var allowedByPdfA4 = allowedByPdfA2 && subtype != "FileAttachment";
        foreach (var (conformance, allowed) in new[] { (PdfAConformance.PdfA1B, allowedByPdfA1), (PdfAConformance.PdfA2B, allowedByPdfA2), (PdfAConformance.PdfA3B, allowedByPdfA2), (PdfAConformance.PdfA4, allowedByPdfA4), (PdfAConformance.PdfA4E, allowedByPdfA4 || subtype == "3D") })
        {
            var errors = GetPdfAErrors(Open(), conformance);
            Assert.Equal(!allowed, errors.Contains($"does not allow the {subtype} annotations", StringComparison.Ordinal));
            Assert.Equal(allowed, errors.Length == 0);
        }

        var converted = Open();
        Assert.Empty(converted.ConvertToPdfA(PdfAConformance.PdfA2B).Violations);
        Assert.Equal(allowedByPdfA2 ? 1 : 0, converted.Pages[0].Annotations.Count);

        PdfDocument Open() => OpenForPdfA(pageEntries: "/Annots [<< /Type /Annot /Subtype /" + subtype + " /Rect [0 0 10 10] /F 4 /AP << /N 5 0 R >> >>]", objects: HandWrittenPdf.Stream("", " /Type /XObject /Subtype /Form /BBox [0 0 10 10]"));
    }

    [Fact]
    public void PdfAChecksTheStreamsOfTheAppearances()
    {
        foreach (var conformance in new[] { PdfAConformance.PdfA1B, PdfAConformance.PdfA2B })
        {
            var document = OpenForPdfA(pageEntries: "/Annots [<< /Type /Annot /Subtype /Square /Rect [0 0 10 10] /F 4 /AP << /N 5 0 R >> >>]", objects: HandWrittenPdf.Stream("", " /Type /XObject /Subtype /Form /BBox [0 0 10 10] /Filter /LZWDecode"));
            Assert.Contains("LZWDecode filter (a form)", GetPdfAErrors(document, conformance));
        }
    }

    [Fact]
    public void PdfA1AllowsJbig2()
    {
        foreach (var (filter, allowed) in new[] { ("JBIG2Decode", true), ("JPXDecode", false) })
        {
            var document = OpenForPdfA("", "<< /XObject << /X 5 0 R >> >>", objects: HandWrittenPdf.Stream("\0", " /Type /XObject /Subtype /Image /Width 1 /Height 1 /BitsPerComponent 1 /ColorSpace /DeviceGray /Filter /" + filter));
            Assert.Equal(allowed, GetPdfAErrors(document, PdfAConformance.PdfA1B).Length == 0);
        }
    }

    [Theory]
    [InlineData("/AcroForm << /Fields [] /XFA [] >>", "XFA")]
    [InlineData("/NeedsRendering true", "NeedsRendering")]
    [InlineData("/OCProperties << /OCGs [] /D << /AS [] >> >>", "AS")]
    [InlineData("/OCProperties << /OCGs [5 0 R] /D << /Order [] >> >>", "Order")]
    public void PdfAForbidsEntriesOfTheCatalog(string entries, string expected)
    {
        foreach (var conformance in new[] { PdfAConformance.PdfA2B, PdfAConformance.PdfA3B, PdfAConformance.PdfA4 })
        {
            Assert.Contains(expected, GetPdfAErrors(Open(), conformance));
        }

        var converted = Open();
        Assert.Empty(converted.ConvertToPdfA(PdfAConformance.PdfA2B).Violations);

        PdfDocument Open() => OpenForPdfA(catalogEntries: entries, objects: "<< /Type /OCG /Name (Layer) >>");
    }

    [Theory]
    [InlineData("BI /W 1 /H 1 /BPC 8 /CS /G /I true ID \0 EI", "<< >>", "Interpolate")]
    [InlineData("BI /W 1 /H 1 /BPC 8 /CS /G /F /LZW ID \u0080\u0000\u0010\u0010 EI", "<< >>", "LZWDecode filter (an inline image)")]
    [InlineData("", "<< /ExtGState << /G << /TR /Identity >> >> >>", "transfer functions")]
    [InlineData("", "<< /ExtGState << /G << /TR2 /Identity >> >> >>", "transfer functions")]
    [InlineData("", "<< /ExtGState << /G << /TR2 /Default >> >> >>", "")]
    public void PdfAChecksTheContentsAndTheGraphicsStates(string content, string resources, string expected)
    {
        foreach (var conformance in new[] { PdfAConformance.PdfA1B, PdfAConformance.PdfA2B, PdfAConformance.PdfA4 })
        {
            var errors = GetPdfAErrors(OpenForPdfA(content, resources), conformance);
            Assert.Contains(expected, errors);
            Assert.Equal(expected.Length == 0, errors.Length == 0);
        }
    }

    [Theory]
    [InlineData(PdfAConformance.PdfA2B, PdfUAConformance.None)]
    [InlineData(PdfAConformance.PdfA4, PdfUAConformance.None)]
    [InlineData(PdfAConformance.None, PdfUAConformance.PdfUA1)]
    public void TheOptionalContentConfigurationsAreNamed(PdfAConformance pdfA, PdfUAConformance pdfUA)
    {
        var document = new PdfDocument { PdfAConformance = pdfA, PdfUAConformance = pdfUA, Language = "en" };
        document.Information.Title = "Title";
        document.Pages.Add(PdfSize.A4);
        document.StructureTree.AddElement("Document");
        document.OptionalContent.AddGroup("Layer");
        document.OptionalContent.Dictionary![PdfName.Create("Configs")] = new PdfArray(
            new PdfDictionary(),
            new PdfDictionary { [PdfNames.Name] = PdfString.FromText("Default") },
            new PdfDictionary { [PdfNames.Name] = PdfString.FromText("Default") },
            new PdfDictionary { [PdfNames.Name] = PdfString.FromText(" ") });

        var read = PdfDocument.Open(document.ToByteArray());

        Assert.Equal("Default (2)", read.OptionalContent.DefaultConfiguration!.Name);
        Assert.Equal(["Configuration 2", "Default", "Default (3)", "Configuration 5"], read.OptionalContent.Configurations.Select(configuration => configuration.Name));
    }

    [Fact]
    public void TheGlyphsOfAType3FontAreCheckedOnce()
    {
        // 200,000 operators that select a font of 20,000 glyphs: 4 billion glyphs when each operator visits them
        var glyphs = string.Concat(Enumerable.Range(0, 20_000).Select(i => string.Create(CultureInfo.InvariantCulture, $"/g{i} 6 0 R ")));
        var document = OpenForPdfA(
            content: "BT " + string.Concat(Enumerable.Repeat("/T 1 Tf ", 200_000)) + "ET",
            resources: "<< /Font << /T 5 0 R >> >>",
            objects:
            [
                "<< /Type /Font /Subtype /Type3 /FontBBox [0 0 1 1] /FontMatrix [1 0 0 1 0 0] /FirstChar 0 /LastChar 0 /Widths [1] /Encoding << /Type /Encoding /Differences [0 /g0] >> /Resources << >> /CharProcs << " + glyphs + ">> >>",
                HandWrittenPdf.Stream("1 0 d0 0 0 0 1 k 0 0 1 1 re f"),
            ]);

        Assert.Contains("page 1 uses DeviceCMYK", GetPdfAErrors(document, PdfAConformance.PdfA2B), StringComparison.Ordinal);
    }

    [Fact]
    public void ConvertToPdfA_DecodesTheContentTwiceAtMost()
    {
        var source = new PdfDocument();
        var page = source.Pages.Add(PdfSize.A4);
        var content = new PdfStream();

        // A long comment: reading its tokens allocates nothing
        var data = Encoding.ASCII.GetBytes("%" + new string('a', 6_000_000) + "\n0.1 0.2 0.3 rg 0 0 10 10 re f");
        content.SetData(data);
        page.Dictionary[PdfNames.Contents] = source.Objects.Add(content);
        var document = PdfDocument.Open(source.ToByteArray());

        // The first decoding also allocates the buffers of the pool
        _ = document.Pages[0].GetContentData();
        var before = GC.GetAllocatedBytesForCurrentThread();
        var result = document.ConvertToPdfA(PdfAConformance.PdfA2B);
        var allocated = GC.GetAllocatedBytesForCurrentThread() - before;

        Assert.True(result.Succeeded, string.Join('\n', result.Violations));
        Assert.True(allocated < 3 * data.Length, $"{allocated} bytes allocated for a content of {data.Length} bytes");
    }

    [Theory]
    [InlineData("BI /W 1 /H 1 /CS /G /BPC 8 /I true", "ID 0 EI", "does not allow the interpolation of images")]
    [InlineData("BI /W 1 /H 1 /CS /G /BPC 8", "/F /L#5AW ID 0 EI", "does not allow the LZWDecode filter (an inline image)")]
    [InlineData("BI /W 1 /H 1 /CS /G /BPC 8", "ID 0 EI", "")]
    public void AnInlineImageInTwoStreamsOfAPageIsChecked(string first, string second, string expected)
    {
        foreach (var isSplit in new[] { true, false })
        {
            var file = new HandWrittenPdf()
                .Add(1, "<< /Type /Catalog /Pages 2 0 R >>")
                .Add(2, "<< /Type /Pages /Kids [3 0 R] /Count 1 >>")
                .Add(3, "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 100 100] /Resources << >> /Contents " + (isSplit ? "[4 0 R 5 0 R]" : "6 0 R") + " >>")
                .Add(4, HandWrittenPdf.Stream(first))
                .Add(5, HandWrittenPdf.Stream(second))
                .Add(6, HandWrittenPdf.Stream(first + "\n" + second));
            var errors = GetPdfAErrors(PdfDocument.Open(file.ToArray()), PdfAConformance.PdfA2B);
            Assert.Contains(expected, errors, StringComparison.Ordinal);
            Assert.Equal(expected.Length == 0, errors.Length == 0);
        }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void TheDefaultColorSpacesAreThoseOfTheResourcesOfAForm(bool formHasResources)
    {
        // The first page has a default color space, the second one has none; a form without resources uses those of the page
        const string ColorSpace = "/ColorSpace << /DefaultRGB [/CalRGB << /WhitePoint [0.95 1 1.09] >>] >>";
        var file = new HandWrittenPdf()
            .Add(1, "<< /Type /Catalog /Pages 2 0 R >>")
            .Add(2, "<< /Type /Pages /Kids [3 0 R 4 0 R] /Count 2 >>")
            .Add(3, "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 100 100] /Resources << " + ColorSpace + " /XObject << /Fm 6 0 R >> >> /Contents 5 0 R >>")
            .Add(4, "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 100 100] /Resources << /XObject << /Fm 6 0 R >> >> /Contents 7 0 R >>")
            .Add(5, HandWrittenPdf.Stream("/Fm Do"))
            .Add(6, HandWrittenPdf.Stream("1 0 0 rg 0 0 100 100 re f", " /Type /XObject /Subtype /Form /BBox [0 0 100 100]" + (formHasResources ? " /Resources << >>" : "")))
            .Add(7, HandWrittenPdf.Stream("/Fm Do"));
        var document = PdfDocument.Open(file.ToArray());
        var errors = new List<string>();
        Conformance.ConformanceWriter.CheckDeviceColorSpaces(document, 2, "CMYK", errors);

        Assert.Contains(formHasResources ? "page 1" : "page 2", Assert.Single(errors));
    }
}
