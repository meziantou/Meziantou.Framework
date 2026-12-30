using System.Formats.Asn1;
using System.Globalization;
using System.Net;
using System.Security.Cryptography;
using System.Security.Cryptography.Pkcs;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using Meziantou.Framework.Imaging;
using Meziantou.Framework.Pdf.Objects;
using Meziantou.Framework.Pdf.Rendering;
using Meziantou.Framework.Pdf.Signing;

namespace Meziantou.Framework.Pdf.Tests;

public sealed class PdfSignerTests
{
    [Fact]
    public void Example_Sign()
    {
        using var certificate = CreateCertificate("rsa");

        #region PdfSigning_Sign
        var document = new PdfDocument();
        document.Pages.Add(PdfSize.A4).CreateContentBuilder()
            .DrawText("Contract", PdfFont.GetStandardFont(PdfStandardFont.Helvetica), 24, 60, 700);

        // The certificate has its private key: X509CertificateLoader.LoadPkcs12FromFile loads one from a .pfx file
        var signed = PdfSigner.Sign(document, new PdfSignatureOptions(certificate) { Reason = "I approve this contract" });

        var signature = PdfSignatureVerifier.Verify(signed).Single();
        var isValid = signature.IsValid && signature.CoversWholeDocument;
        #endregion

        Assert.True(isValid);
        Assert.Equal("I approve this contract", signature.Reason);
        Assert.Equal("Signature1", signature.FieldName);
        Assert.Equal("ETSI.CAdES.detached", signature.SubFilter);
        Assert.Equal(certificate.Thumbprint, signature.Certificate!.Thumbprint);
    }

    [Fact]
    public async Task Example_Timestamp()
    {
        using var certificate = CreateCertificate("rsa");
        using var authority = new TestTimestampAuthority(new DateTimeOffset(2026, 1, 2, 3, 4, 5, TimeSpan.Zero));
        using var httpClient = new HttpClient(authority);
        var document = new PdfDocument();
        document.Pages.Add(PdfSize.A4);

        #region PdfSigning_Timestamp
        // PAdES B-T: the signature is stamped by an RFC 3161 time stamp authority
        var options = new PdfSignatureOptions(certificate)
        {
            TimestampAuthority = new Uri("http://timestamp.example.com/"),
            HttpClient = httpClient,
        };
        var signed = await PdfSigner.SignAsync(document, options, XunitCancellationToken);
        #endregion

        var signature = PdfSignatureVerifier.Verify(signed).Single();
        Assert.True(signature.IsValid);
        Assert.True(signature.IsTimestampValid);
        Assert.Equal(authority.Time, signature.TimestampTime);
        Assert.Equal(1, authority.RequestCount);
        Assert.Throws<ArgumentException>(() => PdfSigner.Sign(document, options));
    }

    [Theory]
    [InlineData("rsa", "SHA256")]
    [InlineData("rsa", "SHA384")]
    [InlineData("rsa", "SHA512")]
    [InlineData("ecdsa", "SHA256")]
    public void SignaturesAreCadesDetached(string key, string hashAlgorithm)
    {
        using var certificate = CreateCertificate(key);
        var signingTime = new DateTimeOffset(2026, 4, 5, 6, 7, 8, TimeSpan.FromHours(2));
        var signed = PdfSigner.Sign(CreateDocument(), new PdfSignatureOptions(certificate)
        {
            HashAlgorithm = new HashAlgorithmName(hashAlgorithm),
            SigningTime = signingTime,
            SignerName = "Signer",
            Location = "Montreal",
            ContactInfo = "signer@example.com",
            FieldName = "Approval",
        });

        var signature = PdfSignatureVerifier.Verify(signed).Single();
        Assert.True(signature.IsValid, signature.Error);
        Assert.Equal("Approval", signature.FieldName);
        Assert.Equal(signingTime, signature.SigningTime);
        Assert.Equal("Signer", signature.SignerName);
        Assert.Equal("Montreal", signature.Location);
        Assert.Equal("signer@example.com", signature.ContactInfo);
        Assert.Null(signature.IsTimestampValid);
        Assert.True(signature.CoversWholeDocument);

        // PAdES: the ESS signing certificate is signed, the signing time is the /M of the dictionary only
        var contents = GetSignatureDictionary(signed).Get<PdfString>(PdfNames.Contents)!.Span;
        var cms = new SignedCms();
        cms.Decode(contents[..GetEncodedLength(contents)]);
        var attributes = cms.SignerInfos[0].SignedAttributes.OfType<CryptographicAttributeObject>().Select(attribute => attribute.Oid.Value).ToList();
        Assert.Contains("1.2.840.113549.1.9.16.2.47", attributes);
        Assert.DoesNotContain("1.2.840.113549.1.9.5", attributes);
        Assert.Equal(hashAlgorithm switch { "SHA384" => "2.16.840.1.101.3.4.2.2", "SHA512" => "2.16.840.1.101.3.4.2.3", _ => "2.16.840.1.101.3.4.2.1" }, cms.SignerInfos[0].DigestAlgorithm.Value);
    }

    [Fact]
    public void ASignatureFieldCreatedByTheFormIsSigned()
    {
        using var certificate = CreateCertificate("rsa");
        var document = CreateDocument();
        document.Form.AddTextField(document.Pages[0], "name", new PdfRectangle(60, 600, 260, 620), new PdfTextFieldOptions { Value = "Jane Doe" });
        document.Form.AddSignatureField(document.Pages[0], "approval", new PdfRectangle(60, 500, 260, 560));
        var data = document.ToByteArray();

        var signed = PdfSigner.Sign(PdfDocument.Open(data), new PdfSignatureOptions(certificate) { FieldName = "approval" });

        var signature = PdfSignatureVerifier.Verify(signed).Single();
        Assert.True(signature.IsValid, signature.Error);
        Assert.Equal("approval", signature.FieldName);
        var read = PdfDocument.Open(signed);
        Assert.Equal(["name", "approval"], read.Form.GetFields().Select(field => field.FullName));
        Assert.True(((PdfSignatureField)read.Form.FindField("approval")!).IsSigned);
        Assert.Single(read.Form.FindField("approval")!.Widgets);
    }

    [Fact]
    public void ASecondSignatureKeepsTheFirstValid()
    {
        using var certificate = CreateCertificate("rsa");
        var first = PdfSigner.Sign(CreateDocument(), new PdfSignatureOptions(certificate) { Reason = "Author" });
        var document = PdfDocument.Open(first);
        document.Information.Title = "Reviewed";

        var second = PdfSigner.Sign(document, new PdfSignatureOptions(certificate) { Reason = "Reviewer" });

        Assert.Equal(first, second.AsSpan(0, first.Length).ToArray());
        var signatures = PdfSignatureVerifier.Verify(second);
        Assert.Equal(["Signature1", "Signature2"], signatures.Select(signature => signature.FieldName));
        Assert.All(signatures, signature => Assert.True(signature.IsValid, signature.Error));
        Assert.False(signatures[0].CoversWholeDocument);
        Assert.True(signatures[1].CoversWholeDocument);
        Assert.Equal("Reviewed", PdfDocument.Open(second).Information.Title);
    }

    [Fact]
    public void ChangesAreDetected()
    {
        using var certificate = CreateCertificate("rsa");
        var signed = PdfSigner.Sign(CreateDocument(), new PdfSignatureOptions(certificate));

        // A byte of the signed content
        var modified = (byte[])signed.Clone();
        var text = Encoding.Latin1.GetString(modified);
        modified[text.IndexOf("%%EOF", StringComparison.Ordinal) + 1] = (byte)'X';
        var signature = PdfSignatureVerifier.Verify(modified).Single();
        Assert.False(signature.IsDocumentIntact);
        Assert.False(signature.IsValid);

        // Bytes appended after the signature: they are not signed
        var appended = signed.Concat("\n% comment\n"u8.ToArray()).ToArray();
        signature = PdfSignatureVerifier.Verify(appended).Single();
        Assert.True(signature.IsValid);
        Assert.False(signature.CoversWholeDocument);
    }

    [Fact]
    public void EncryptedDocumentsAreSigned()
    {
        using var certificate = CreateCertificate("rsa");
        var document = CreateDocument();
        document.Encryption = new PdfEncryption("user", "owner") { Algorithm = PdfEncryptionAlgorithm.AesWith128BitKey };
        var encrypted = PdfDocument.Open(document.ToByteArray(), new PdfReadOptions { Password = "user" });

        var signed = PdfSigner.Sign(encrypted, new PdfSignatureOptions(certificate) { Reason = "Encrypted" });

        var signature = PdfSignatureVerifier.Verify(signed, new PdfReadOptions { Password = "user" }).Single();
        Assert.True(signature.IsValid, signature.Error);
        Assert.Equal("Encrypted", signature.Reason);
        Assert.Throws<PdfPasswordException>(() => PdfSignatureVerifier.Verify(signed));
    }

    [Fact]
    public void CertificateEncryptedDocumentsAreSigned()
    {
        using var certificate = CreateCertificate("rsa");
        var document = CreateDocument();
        document.Encryption = new PdfEncryption(new PdfEncryptionRecipient(certificate)) { Algorithm = PdfEncryptionAlgorithm.AesWith128BitKey };

        // The new encryption is reopened with the certificate of the recipient, which has its private key
        var signed = PdfSigner.Sign(document, new PdfSignatureOptions(certificate) { Reason = "Encrypted" });

        var signature = PdfSignatureVerifier.Verify(signed, new PdfReadOptions { Certificate = certificate }).Single();
        Assert.True(signature.IsValid, signature.Error);
        Assert.Equal("Encrypted", signature.Reason);
        Assert.Throws<PdfPasswordException>(() => PdfSignatureVerifier.Verify(signed));
    }

    [Fact]
    public void TheCertificateAndTheReservedSpaceAreChecked()
    {
        using var certificate = CreateCertificate("rsa");
        using var publicOnly = X509CertificateLoader.LoadCertificate(certificate.RawData);

        Assert.Throws<ArgumentException>(() => PdfSigner.Sign(CreateDocument(), new PdfSignatureOptions(publicOnly)));
        Assert.Throws<InvalidOperationException>(() => PdfSigner.Sign(CreateDocument(), new PdfSignatureOptions(certificate) { ReservedSize = 16 }));
        Assert.Throws<InvalidOperationException>(() => PdfSigner.Sign(new PdfDocument(), new PdfSignatureOptions(certificate)));
    }

    [Fact]
    public void InvalidSignaturesAreReported()
    {
        using var certificate = CreateCertificate("rsa");
        var signed = Encoding.Latin1.GetString(PdfSigner.Sign(CreateDocument(), new PdfSignatureOptions(certificate)));

        // The format is renamed in place: the offsets of the file do not change
        var unknownFormat = Encoding.Latin1.GetBytes(signed.Replace("/ETSI.CAdES.detached", "/ETSI.CAdES.unknown1", StringComparison.Ordinal));
        Assert.Contains("is not supported", PdfSignatureVerifier.Verify(unknownFormat).Single().Error, StringComparison.Ordinal);

        // The byte ranges must be in the file, in order
        var shifted = Encoding.Latin1.GetBytes(signed.Replace("/ByteRange [0 ", "/ByteRange [9 ", StringComparison.Ordinal));
        Assert.False(PdfSignatureVerifier.Verify(shifted).Single().IsValid);
        var outOfFile = Encoding.Latin1.GetBytes(signed.Replace("/ByteRange [0 ", "/ByteRange [0 9", StringComparison.Ordinal).Remove(signed.IndexOf("/ByteRange [0 ", StringComparison.Ordinal) + 30, 1));
        Assert.NotNull(PdfSignatureVerifier.Verify(outOfFile).Single().Error);
        Assert.Empty(PdfSignatureVerifier.Verify(CreateDocument().ToByteArray()));

        // The bytes left out must be the signature itself: a gap that also leaves out other bytes could hide them
        var ranges = PdfSignatureVerifier.Verify(Encoding.Latin1.GetBytes(signed)).Single().ByteRanges;
        var original = $"[0 {ranges[0].Length} {ranges[1].Offset} {ranges[1].Length}";
        var wider = $"[0 {ranges[0].Length - 2} {ranges[1].Offset} {ranges[1].Length}".PadRight(original.Length);
        var wrapped = Encoding.Latin1.GetBytes(signed.Replace("/ByteRange " + original, "/ByteRange " + wider, StringComparison.Ordinal));
        Assert.Contains("are not the /Contents", PdfSignatureVerifier.Verify(wrapped).Single().Error, StringComparison.Ordinal);
    }

    [Fact]
    public void SignatureMetadataIsReadFromTheSignedRevision()
    {
        using var certificate = CreateCertificate("rsa");
        var signed = PdfSigner.Sign(CreateDocument(), new PdfSignatureOptions(certificate) { SignerName = "Alice", Reason = "Approved" });

        // The signature dictionary is changed by an update: the signed bytes are intact
        var document = PdfDocument.Open(signed);
        var dictionary = GetSignatureDictionary(document);
        dictionary[PdfName.Create("Name")] = PdfString.FromText("Mallory");
        dictionary[PdfName.Create("Reason")] = PdfString.FromText("Rejected");
        var changed = SaveIncremental(document);

        var signature = PdfSignatureVerifier.Verify(changed).Single();
        Assert.True(signature.IsValid, signature.Error);
        Assert.False(signature.CoversWholeDocument);
        Assert.Equal("Alice", signature.SignerName);
        Assert.Equal("Approved", signature.Reason);
        var modification = signature.Modifications.Single();
        Assert.Equal(PdfModificationKind.Signature, modification.Kind);
        Assert.Equal("Signature1", modification.FieldName);
        Assert.False(modification.IsNewObject);

        // A byte range changed after the signature is reported
        dictionary[PdfName.Create("ByteRange")] = PdfArray.FromNumbers(0, 10, 20, 30);
        Assert.NotNull(PdfSignatureVerifier.Verify(SaveIncremental(document)).Single().Error);
    }

    [Fact]
    public void FieldNamesAreUnique()
    {
        using var certificate = CreateCertificate("rsa");

        // A text field named Approval, a field without name whose kid is Signature1, and an unsigned signature field
        var document = CreateDocument();
        var text = document.Objects.Add(new PdfDictionary { [PdfName.Create("FT")] = PdfName.Create("Tx"), [PdfName.Create("T")] = PdfString.FromText("Approval") });
        var kid = document.Objects.Add(new PdfDictionary { [PdfName.Create("FT")] = PdfName.Create("Tx"), [PdfName.Create("T")] = PdfString.FromText("Signature1") });
        var parent = document.Objects.Add(new PdfDictionary { [PdfNames.Kids] = new PdfArray(kid) });
        var empty = document.Objects.Add(new PdfDictionary
        {
            [PdfNames.Type] = PdfNames.Annot,
            [PdfNames.Subtype] = PdfName.Create("Widget"),
            [PdfName.Create("FT")] = PdfName.Create("Sig"),
            [PdfName.Create("T")] = PdfString.FromText("Empty"),
            [PdfNames.Rect] = PdfArray.FromNumbers(0, 0, 0, 0),
            [PdfNames.P] = document.Pages[0].Reference,
        });
        document.Pages[0].Dictionary[PdfNames.Annots] = new PdfArray(empty);
        document.Catalog[PdfNames.AcroForm] = new PdfDictionary { [PdfName.Create("Fields")] = new PdfArray(text, parent, empty) };
        var file = document.ToByteArray();

        Assert.Throws<ArgumentException>(() => PdfSigner.Sign(PdfDocument.Open(file), new PdfSignatureOptions(certificate) { FieldName = "Approval" }));
        Assert.Throws<ArgumentException>(() => PdfSigner.Sign(PdfDocument.Open(file), new PdfSignatureOptions(certificate) { FieldName = "Signature1" }));
        Assert.Throws<ArgumentException>(() => PdfSigner.Sign(PdfDocument.Open(file), new PdfSignatureOptions(certificate) { FieldName = "a.b" }));

        // The generated name is not the name of the kid
        var generated = PdfSignatureVerifier.Verify(PdfSigner.Sign(PdfDocument.Open(file), new PdfSignatureOptions(certificate))).Single();
        Assert.Equal("Signature2", generated.FieldName);

        // The unsigned signature field is signed, once
        var filled = PdfSigner.Sign(PdfDocument.Open(file), new PdfSignatureOptions(certificate) { FieldName = "Empty" });
        var signature = PdfSignatureVerifier.Verify(filled).Single();
        Assert.True(signature.IsValid, signature.Error);
        Assert.Equal("Empty", signature.FieldName);
        Assert.HasCount(3, PdfDocument.Open(filled).Catalog.Get<PdfDictionary>(PdfNames.AcroForm)!.Get<PdfArray>(PdfName.Create("Fields"))!);
        Assert.Throws<ArgumentException>(() => PdfSigner.Sign(PdfDocument.Open(filled), new PdfSignatureOptions(certificate) { FieldName = "Empty" }));
    }

    [Theory]
    [InlineData(PdfCertificationLevel.NoChanges)]
    [InlineData(PdfCertificationLevel.FormFilling)]
    [InlineData(PdfCertificationLevel.FormFillingAndAnnotations)]
    public void CertificationPermissionsAreCheckedBeforeSigning(PdfCertificationLevel level)
    {
        using var certificate = CreateCertificate("rsa");
        var certified = PdfSigner.Sign(CreateDocument(), new PdfSignatureOptions(certificate) { Certification = level });

        // The DocMDP transform of the signature, and the permissions of the catalog (12.8.2.2, 12.8.4.2)
        var document = PdfDocument.Open(certified);
        var dictionary = GetSignatureDictionary(document);
        var reference = (PdfDictionary)dictionary.Get<PdfArray>(PdfName.Create("Reference"))!.GetResolved(0);
        Assert.Equal("DocMDP", reference.GetName(PdfName.Create("TransformMethod"))!.Value);
        Assert.Equal((long)level, reference.Get<PdfDictionary>(PdfName.Create("TransformParams"))!.GetInteger(PdfNames.P));
        Assert.Same(dictionary, document.Catalog.Get<PdfDictionary>(PdfName.Create("Perms"))!.Get<PdfDictionary>(PdfName.Create("DocMDP")));
        Assert.Equal(level, PdfSignatureVerifier.Verify(certified).Single().CertificationLevel);

        if (level == PdfCertificationLevel.NoChanges)
        {
            Assert.Throws<InvalidOperationException>(() => PdfSigner.Sign(PdfDocument.Open(certified), new PdfSignatureOptions(certificate)));
            return;
        }

        var signatures = PdfSignatureVerifier.Verify(PdfSigner.Sign(PdfDocument.Open(certified), new PdfSignatureOptions(certificate)));
        Assert.All(signatures, signature => Assert.True(signature.IsValid, signature.Error));
        Assert.True(signatures[0].AreModificationsPermitted);
        Assert.Equal([PdfModificationKind.Signature], signatures[0].Modifications.Select(modification => modification.Kind).Distinct());
        Assert.Null(signatures[1].CertificationLevel);

        // A certification signature is the first signature
        Assert.Throws<InvalidOperationException>(() => PdfSigner.Sign(PdfDocument.Open(certified), new PdfSignatureOptions(certificate) { Certification = level }));
    }

    [Theory]
    [InlineData(PdfCertificationLevel.NoChanges, false, false)]
    [InlineData(PdfCertificationLevel.FormFilling, true, false)]
    [InlineData(PdfCertificationLevel.FormFillingAndAnnotations, true, true)]
    public void ChangesAfterACertificationAreChecked(PdfCertificationLevel level, bool formFillingAllowed, bool annotationAllowed)
    {
        using var certificate = CreateCertificate("rsa");
        var certified = PdfSigner.Sign(CreateDocumentWithTextField(), new PdfSignatureOptions(certificate) { Certification = level });

        var filled = PdfDocument.Open(certified);
        GetField(filled, "Name")[PdfName.Create("V")] = PdfString.FromText("Filled");
        var signature = PdfSignatureVerifier.Verify(SaveIncremental(filled)).Single();
        Assert.Equal(PdfModificationKind.FormFilling, signature.Modifications.Single().Kind);
        Assert.Equal("Name", signature.Modifications.Single().FieldName);
        Assert.Equal(formFillingAllowed, signature.AreModificationsPermitted);
        Assert.Equal(formFillingAllowed, signature.IsValid);

        var annotated = PdfDocument.Open(certified);
        annotated.Pages[0].Annotations.AddLink(new PdfRectangle(10, 10, 30, 30), new Uri("https://example.com/"));
        signature = PdfSignatureVerifier.Verify(SaveIncremental(annotated)).Single();
        Assert.Contains(PdfModificationKind.Annotation, signature.Modifications.Select(modification => modification.Kind));
        Assert.DoesNotContain(PdfModificationKind.Other, signature.Modifications.Select(modification => modification.Kind));
        Assert.Equal(annotationAllowed, signature.AreModificationsPermitted);

        // The content of a page is never allowed to change
        var drawn = PdfDocument.Open(certified);
        drawn.Pages[0].CreateContentBuilder().DrawText("Added", PdfFont.GetStandardFont(PdfStandardFont.Helvetica), 12, 60, 600);
        signature = PdfSignatureVerifier.Verify(SaveIncremental(drawn)).Single();
        Assert.Contains(PdfModificationKind.Other, signature.Modifications.Select(modification => modification.Kind));
        Assert.False(signature.AreModificationsPermitted);
        Assert.False(signature.IsValid);
        Assert.True(signature.IsDocumentIntact);
    }

    [Theory]
    [InlineData("None", PdfCertificationLevel.FormFilling, false)]
    [InlineData("None", PdfCertificationLevel.FormFillingAndAnnotations, false)]
    [InlineData("Empty", PdfCertificationLevel.FormFilling, false)]
    [InlineData("KidWidget", PdfCertificationLevel.FormFilling, false)]
    [InlineData("NoAppearance", PdfCertificationLevel.FormFilling, true)]
    [InlineData("Signed", PdfCertificationLevel.FormFilling, true)]
    [InlineData("Signed", PdfCertificationLevel.FormFillingAndAnnotations, true)]
    public void ASignatureFieldAddedAfterACertificationIsSignedOrShowsNothing(string signatureValue, PdfCertificationLevel level, bool isPermitted)
    {
        using var certificate = CreateCertificate("rsa");
        var certified = PdfSigner.Sign(CreateDocument(), new PdfSignatureOptions(certificate) { Certification = level });

        var changed = PdfDocument.Open(certified);
        var page = changed.Pages[0];
        var appearance = new PdfStream(new PdfDictionary { [PdfNames.Type] = PdfNames.XObject, [PdfNames.Subtype] = PdfName.Create("Form"), [PdfNames.BBox] = PdfArray.FromNumbers(0, 0, 595, 842) }, "1 1 1 rg 0 0 595 842 re f"u8.ToArray());
        var field = new PdfDictionary { [PdfName.Create("FT")] = PdfName.Create("Sig"), [PdfName.Create("T")] = PdfString.FromText("Added") };
        var fieldReference = changed.Objects.Add(field);
        var widget = signatureValue == "KidWidget" ? new PdfDictionary { [PdfNames.Parent] = fieldReference } : field;
        var widgetReference = widget == field ? fieldReference : changed.Objects.Add(widget);
        if (widget != field)
        {
            field[PdfNames.Kids] = new PdfArray(widgetReference);
        }

        widget[PdfNames.Type] = PdfNames.Annot;
        widget[PdfNames.Subtype] = PdfName.Create("Widget");
        widget[PdfNames.Rect] = PdfArray.FromNumbers(0, 0, 595, 842);
        widget[PdfNames.P] = page.Reference;
        if (signatureValue != "NoAppearance")
        {
            widget[PdfName.Create("AP")] = new PdfDictionary { [PdfNames.N] = changed.Objects.Add(appearance) };
        }

        if (signatureValue == "Empty")
        {
            field[PdfName.Create("V")] = changed.Objects.Add(new PdfDictionary { [PdfNames.Type] = PdfName.Create("Sig") });
        }

        changed.Catalog.Get<PdfDictionary>(PdfNames.AcroForm)!.Get<PdfArray>(PdfName.Create("Fields"))!.Add(fieldReference);
        page.Dictionary.Get<PdfArray>(PdfNames.Annots)!.Add(widgetReference);
        var file = signatureValue == "Signed" ? PdfSigner.Sign(changed, new PdfSignatureOptions(certificate) { FieldName = "Added" }) : SaveIncremental(changed);

        var signature = PdfSignatureVerifier.Verify(file).Single(signature => signature.CertificationLevel is not null);
        Assert.True(signature.IsDocumentIntact);
        Assert.Equal(isPermitted, signature.AreModificationsPermitted);
        Assert.Equal(isPermitted, signature.IsValid);
        Assert.Equal(!isPermitted, signature.Modifications.Any(modification => modification.Kind is PdfModificationKind.Other));
        if (!isPermitted)
        {
            Assert.Contains(signature.Modifications, modification => modification is { Kind: PdfModificationKind.Other, FieldName: "Added" });
        }
    }

    [Theory]
    [InlineData("Certification", false)]
    [InlineData("CertificationCopy", false)]
    [InlineData("Approval", false)]
    [InlineData("PlantedApproval", false)]
    [InlineData("Existing", false)]
    [InlineData("OwnThenOtherUpdates", true)]
    [InlineData("OwnThenMoved", false)]
    public void ASignatureFieldIsSignedByItsOwnSignatureOnly(string scenario, bool isPermitted)
    {
        using var certificate = CreateCertificate("rsa");
        var document = CreateDocument();
        if (scenario == "Existing")
        {
            document.Form.AddSignatureField(document.Pages[0], "Added", new PdfRectangle(0, 0, 500, 500));
        }

        else if (scenario == "PlantedApproval")
        {
            // The document that the signers receive has the object of the field, which its form does not list
            document.Catalog[PdfName.Create("Planted")] = document.Objects.Add(CreateField(document, "Added"));
        }

        var file = PdfSigner.Sign(document, new PdfSignatureOptions(certificate) { FieldName = "Author", Certification = PdfCertificationLevel.FormFilling });
        var value = PdfName.Create("V");

        if (scenario is "Approval" or "PlantedApproval")
        {
            file = PdfSigner.Sign(PdfDocument.Open(file), new PdfSignatureOptions(certificate) { FieldName = "Approval" });
        }

        var changed = PdfDocument.Open(file);
        var source = PdfSignatureFields.GetFields(changed).Single(field => field.Name == (scenario is "Approval" or "PlantedApproval" ? "Approval" : "Author")).Field;
        if (scenario == "Existing")
        {
            PdfSignatureFields.GetFields(changed).Single(field => field.Name == "Added").Field[value] = source[value];
            file = SaveIncremental(changed);
        }
        else
        {
            var fieldReference = changed.Catalog[PdfName.Create("Planted")] as PdfReference ?? changed.Objects.Add(CreateField(changed, "Added"));
            var field = (PdfDictionary)fieldReference.Resolve();
            if (!scenario.StartsWith("Own", StringComparison.Ordinal))
            {
                field[value] = scenario == "CertificationCopy" ? changed.Objects.Add(Copy((PdfDictionary)source.GetResolved(value)!)) : source[value];
            }

            changed.Catalog.Get<PdfDictionary>(PdfNames.AcroForm)!.Get<PdfArray>(PdfName.Create("Fields"))!.Add(fieldReference);
            changed.Pages[0].Dictionary.Get<PdfArray>(PdfNames.Annots)!.Add(fieldReference);
            if (!scenario.StartsWith("Own", StringComparison.Ordinal))
            {
                file = SaveIncremental(changed);
            }
        }

        if (scenario.StartsWith("Own", StringComparison.Ordinal))
        {
            file = PdfSigner.Sign(changed, new PdfSignatureOptions(certificate) { FieldName = "Added" });
            var updated = PdfDocument.Open(file);
            updated.Catalog[PdfName.Create("DSS")] = new PdfDictionary();
            file = SaveIncremental(updated);
            if (scenario == "OwnThenMoved")
            {
                var moved = PdfDocument.Open(file);
                PdfSignatureFields.GetFields(moved).Single(field => field.Name == "Added").Field[PdfNames.Rect] = PdfArray.FromNumbers(0, 0, 595, 842);
                file = SaveIncremental(moved);
            }
        }

        var signature = PdfSignatureVerifier.Verify(file).Single(signature => signature.CertificationLevel is not null && signature.FieldName == "Author");
        Assert.True(signature.IsDocumentIntact);
        Assert.True(signature.IsSignatureValid);
        Assert.Equal(isPermitted, signature.AreModificationsPermitted);
        Assert.Equal(isPermitted, signature.IsValid);
        Assert.Equal(!isPermitted, signature.Modifications.Any(modification => modification is { Kind: PdfModificationKind.Other, FieldName: "Added" }));

        static PdfDictionary Copy(PdfDictionary dictionary)
        {
            var copy = new PdfDictionary();
            foreach (var (key, item) in dictionary)
            {
                copy[key] = item;
            }

            return copy;
        }

        static PdfDictionary CreateField(PdfDocument document, string name) => new()
        {
            [PdfNames.Type] = PdfNames.Annot,
            [PdfNames.Subtype] = PdfName.Create("Widget"),
            [PdfName.Create("FT")] = PdfName.Create("Sig"),
            [PdfName.Create("T")] = PdfString.FromText(name),
            [PdfNames.Rect] = PdfArray.FromNumbers(0, 0, 500, 500),
            [PdfNames.P] = document.Pages[0].Reference,
            [PdfName.Create("AP")] = new PdfDictionary { [PdfNames.N] = document.Objects.Add(new PdfStream(new PdfDictionary { [PdfNames.Type] = PdfNames.XObject, [PdfNames.Subtype] = PdfName.Create("Form"), [PdfNames.BBox] = PdfArray.FromNumbers(0, 0, 500, 500) }, "1 1 1 rg 0 0 500 500 re f"u8.ToArray())) },
        };
    }

    [Fact]
    public void AFieldOfTheSignedRevisionThatIsNotInTheFormIsANewField()
    {
        // A field the signed revision has but its form does not (an object no one references, which the signer does not
        // see) is a new field when an update adds it to the form and to a page: it is not the filling of a form
        using var certificate = CreateCertificate("rsa");
        var document = CreateDocumentWithTextField();
        var hidden = document.Objects.Add(new PdfDictionary
        {
            [PdfNames.Type] = PdfNames.Annot,
            [PdfNames.Subtype] = PdfName.Create("Widget"),
            [PdfName.Create("FT")] = PdfName.Create("Tx"),
            [PdfName.Create("T")] = PdfString.FromText("Hidden"),
            [PdfName.Create("V")] = PdfString.FromText("Shown after the signature"),
            [PdfNames.Rect] = PdfArray.FromNumbers(10, 10, 300, 30),
        });
        document.Catalog[PdfName.Create("Planted")] = hidden;
        var certified = PdfSigner.Sign(document, new PdfSignatureOptions(certificate) { Certification = PdfCertificationLevel.FormFilling });

        var changed = PdfDocument.Open(certified);
        var planted = (PdfReference)changed.Catalog[PdfName.Create("Planted")]!;
        changed.Catalog.Get<PdfDictionary>(PdfNames.AcroForm)!.Get<PdfArray>(PdfName.Create("Fields"))!.Add(planted);
        changed.Pages[0].Dictionary[PdfNames.Annots] = new PdfArray(planted);
        var info = PdfSignatureVerifier.Verify(SaveIncremental(changed)).Single();
        Assert.True(info.IsDocumentIntact);
        Assert.Contains(PdfModificationKind.Other, info.Modifications.Select(modification => modification.Kind));
        Assert.False(info.AreModificationsPermitted);
        Assert.False(info.IsValid);
    }

    [Fact]
    public void AFieldOfTheSignedRevisionListedByTheFormWithAnotherGenerationIsANewField()
    {
        // The form lists "4 0 R", but the object 4 of the signed revision has the generation 1: the reference resolves to
        // the null object, and the field is not in the form. An update that adds "4 1 R" to the form adds a new field,
        // although the form already lists the object number 4: it is not the filling of a form
        using var certificate = CreateCertificate("rsa");
        var original = new HandWrittenPdf()
            .Add(1, "<< /Type /Catalog /Pages 2 0 R /AcroForm << /Fields [4 0 R] >> >>")
            .Add(2, "<< /Type /Pages /Kids [3 0 R] /Count 1 >>")
            .Add(3, "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 100 100] >>")
            .ToArray();
        var withHiddenField = HandWrittenPdf.AppendUpdate(original, [(4, "<< /FT /Tx /T (Hidden) /V (Shown after the signature) >>")], "<< /Size 5 /Root 1 0 R /Prev {prev} >>", generation: 1);
        var certified = PdfSigner.Sign(PdfDocument.Open(withHiddenField), new PdfSignatureOptions(certificate) { Certification = PdfCertificationLevel.FormFilling });
        Assert.DoesNotContain(PdfSignatureFields.GetFields(PdfDocument.Open(certified)), field => field.Name == "Hidden");

        var changed = PdfDocument.Open(certified);
        changed.Catalog.Get<PdfDictionary>(PdfNames.AcroForm)!.Get<PdfArray>(PdfName.Create("Fields"))!.Add(changed.Objects.GetEntry(4)!.Reference);
        var attacked = SaveIncremental(changed);
        Assert.Contains(PdfSignatureFields.GetFields(PdfDocument.Open(attacked)), field => field.Name == "Hidden");

        var info = PdfSignatureVerifier.Verify(attacked).Single();
        Assert.True(info.IsDocumentIntact);
        Assert.Contains(PdfModificationKind.Other, info.Modifications.Select(modification => modification.Kind));
        Assert.False(info.AreModificationsPermitted);
        Assert.False(info.IsValid);
    }

    [Fact]
    public void LockedFieldsCannotChange()
    {
        using var certificate = CreateCertificate("rsa");
        var document = CreateDocumentWithTextField();
        var other = document.Objects.Add(new PdfDictionary { [PdfName.Create("FT")] = PdfName.Create("Tx"), [PdfName.Create("T")] = PdfString.FromText("Other") });
        document.Catalog.Get<PdfDictionary>(PdfNames.AcroForm)!.Get<PdfArray>(PdfName.Create("Fields"))!.Add(other);
        var signed = PdfSigner.Sign(document, new PdfSignatureOptions(certificate) { FieldLock = new PdfFieldLock(PdfFieldLockAction.Include, ["Name"]) });

        // The FieldMDP transform of the signature and the lock of its field (12.8.2.4, 12.7.5.5)
        var read = PdfDocument.Open(signed);
        var reference = (PdfDictionary)GetField(read, "Signature1").Get<PdfDictionary>(PdfName.Create("V"))!.Get<PdfArray>(PdfName.Create("Reference"))!.GetResolved(0);
        Assert.Equal("FieldMDP", reference.GetName(PdfName.Create("TransformMethod"))!.Value);
        Assert.Equal("Include", reference.Get<PdfDictionary>(PdfName.Create("TransformParams"))!.GetName(PdfName.Create("Action"))!.Value);
        Assert.Equal("SigFieldLock", GetField(read, "Signature1").Get<PdfDictionary>(PdfName.Create("Lock"))!.GetName(PdfNames.Type)!.Value);
        var info = PdfSignatureVerifier.Verify(signed).Single();
        Assert.Equal(PdfFieldLockAction.Include, info.FieldLock!.Action);
        Assert.Equal(["Name"], info.FieldLock.Fields);

        GetField(read, "Other")[PdfName.Create("V")] = PdfString.FromText("Allowed");
        Assert.True(PdfSignatureVerifier.Verify(SaveIncremental(read)).Single().IsValid);

        var locked = PdfDocument.Open(signed);
        GetField(locked, "Name")[PdfName.Create("V")] = PdfString.FromText("Changed");
        info = PdfSignatureVerifier.Verify(SaveIncremental(locked)).Single();
        Assert.False(info.AreModificationsPermitted);
        Assert.False(info.IsValid);

        Assert.Throws<ArgumentException>(() => new PdfFieldLock(PdfFieldLockAction.Include));
    }

    [Theory]
    [InlineData("Rename", null)]
    [InlineData("Rename", PdfCertificationLevel.FormFilling)]
    [InlineData("RenameExclude", null)]
    [InlineData("RenameParent", null)]
    [InlineData("RenameParent", PdfCertificationLevel.FormFilling)]
    [InlineData("Detach", null)]
    [InlineData("Detach", PdfCertificationLevel.FormFillingAndAnnotations)]
    [InlineData("RemoveFromFields", null)]
    public void ALockedFieldIsLockedUnderItsSignedName(string attack, PdfCertificationLevel? level)
    {
        // The lock applies to the field the document had when it was signed, whatever its name becomes
        using var certificate = CreateCertificate("rsa");
        var document = CreateDocumentWithGroup();
        var fieldLock = attack switch
        {
            "Rename" or "RemoveFromFields" => new PdfFieldLock(PdfFieldLockAction.Include, ["Name"]),
            "RenameExclude" => new PdfFieldLock(PdfFieldLockAction.Exclude, ["Group"]),
            _ => new PdfFieldLock(PdfFieldLockAction.Include, ["Group.Item"]),
        };
        var signed = PdfSigner.Sign(document, new PdfSignatureOptions(certificate) { FieldLock = fieldLock, Certification = level });

        var changed = PdfDocument.Open(signed);
        var fields = changed.Catalog.Get<PdfDictionary>(PdfNames.AcroForm)!.Get<PdfArray>(PdfName.Create("Fields"))!;
        var group = GetField(changed, "Group");
        var item = (PdfDictionary)group.Get<PdfArray>(PdfNames.Kids)!.GetResolved(0)!;
        switch (attack)
        {
            case "Rename" or "RenameExclude":
                // An Exclude lock does not apply to the fields it lists
                var name = GetField(changed, "Name");
                name[PdfName.Create("T")] = PdfString.FromText(attack == "Rename" ? "Name2" : "Group");
                name[PdfName.Create("V")] = PdfString.FromText("Changed");
                break;

            case "RenameParent":
                group[PdfName.Create("T")] = PdfString.FromText("Group2");
                item[PdfName.Create("V")] = PdfString.FromText("Changed");
                break;

            case "Detach":
                // The field stays a widget of the page, and is no longer part of the form
                group[PdfNames.Kids] = new PdfArray();
                item[PdfName.Create("V")] = PdfString.FromText("Changed");
                break;

            case "RemoveFromFields":
                fields.RemoveAt(0);
                break;
        }

        var info = PdfSignatureVerifier.Verify(SaveIncremental(changed)).Single();
        Assert.True(info.IsDocumentIntact);
        Assert.False(info.AreModificationsPermitted);
        Assert.False(info.IsValid);
    }

    [Theory]
    [InlineData("Direct")]
    [InlineData("String")]
    [InlineData("Stream")]
    [InlineData("DefaultValue")]
    [InlineData("Options")]
    [InlineData("Inherited")]
    [InlineData("InheritedReplaced")]
    public void TheObjectsOfALockedFieldAreLocked(string kind)
    {
        using var certificate = CreateCertificate("rsa");
        var document = CreateDocumentWithGroup();
        AddFields(document, document.Objects.Add(new PdfDictionary { [PdfName.Create("FT")] = PdfName.Create("Tx"), [PdfName.Create("T")] = PdfString.FromText("Other"), [PdfName.Create("V")] = document.Objects.Add(PdfString.FromText("Before")) }));
        var name = GetField(document, "Name");
        var group = GetField(document, "Group");
        var lockedName = kind.StartsWith("Inherited", StringComparison.Ordinal) ? "Group.Item" : "Name";
        switch (kind)
        {
            case "Direct":
                name[PdfName.Create("V")] = PdfString.FromText("100 EUR");
                break;
            case "String":
                name[PdfName.Create("V")] = document.Objects.Add(PdfString.FromText("100 EUR"));
                break;
            case "Stream":
                name[PdfName.Create("V")] = document.Objects.Add(new PdfStream([], "100 EUR"u8));
                break;
            case "DefaultValue":
                name[PdfName.Create("DV")] = document.Objects.Add(PdfString.FromText("100 EUR"));
                break;
            case "Options":
                name[PdfName.Create("Opt")] = document.Objects.Add(new PdfArray(PdfString.FromText("100 EUR")));
                break;
            default:
                group[PdfName.Create("V")] = document.Objects.Add(PdfString.FromText("100 EUR"));
                break;
        }

        var signed = PdfSigner.Sign(document, new PdfSignatureOptions(certificate) { FieldLock = new PdfFieldLock(PdfFieldLockAction.Include, [lockedName]) });
        var changed = PdfDocument.Open(signed);
        name = GetField(changed, "Name");
        group = GetField(changed, "Group");
        switch (kind)
        {
            case "Direct":
                name[PdfName.Create("V")] = PdfString.FromText("999 EUR");
                break;
            case "String":
                changed.Objects.Set((PdfReference)name[PdfName.Create("V")]!, PdfString.FromText("999 EUR"));
                break;
            case "Stream":
                changed.Objects.Set((PdfReference)name[PdfName.Create("V")]!, new PdfStream([], "999 EUR"u8));
                break;
            case "DefaultValue":
                changed.Objects.Set((PdfReference)name[PdfName.Create("DV")]!, PdfString.FromText("999 EUR"));
                break;
            case "Options":
                changed.Objects.Set((PdfReference)name[PdfName.Create("Opt")]!, new PdfArray(PdfString.FromText("999 EUR")));
                break;
            case "Inherited":
                changed.Objects.Set((PdfReference)group[PdfName.Create("V")]!, PdfString.FromText("999 EUR"));
                break;
            default:
                group[PdfName.Create("V")] = PdfString.FromText("999 EUR");
                break;
        }

        var signature = PdfSignatureVerifier.Verify(SaveIncremental(changed)).Single();
        Assert.True(signature.IsDocumentIntact);
        Assert.False(signature.AreModificationsPermitted);
        Assert.False(signature.IsValid);
        Assert.Equal(lockedName, signature.Modifications.Single().FieldName);

        // Filling the field that is not locked, then a second signature: the lock allows them
        var filled = PdfDocument.Open(signed);
        filled.Objects.Set((PdfReference)GetField(filled, "Other")[PdfName.Create("V")]!, PdfString.FromText("After"));
        var countersigned = PdfSigner.Sign(filled, new PdfSignatureOptions(certificate));
        signature = PdfSignatureVerifier.Verify(countersigned)[0];
        Assert.True(signature.IsValid, string.Join(", ", signature.Modifications));
        Assert.Contains(signature.Modifications, modification => modification is { Kind: PdfModificationKind.FormFilling, FieldName: "Other" });
    }

    [Theory]
    [InlineData("string")]
    [InlineData("stream")]
    public void FillingAFieldWhoseValueIsAnObjectOfItsOwnIsFormFilling(string kind)
    {
        using var certificate = CreateCertificate("rsa");
        var document = CreateDocumentWithTextField();
        GetField(document, "Name")[PdfName.Create("V")] = document.Objects.Add(CreateValue("Before"));
        var certified = PdfSigner.Sign(document, new PdfSignatureOptions(certificate) { Certification = PdfCertificationLevel.FormFilling });

        var filled = PdfDocument.Open(certified);
        filled.Objects.Set((PdfReference)GetField(filled, "Name")[PdfName.Create("V")]!, CreateValue("After"));
        var signature = PdfSignatureVerifier.Verify(SaveIncremental(filled)).Single();

        Assert.True(signature.IsValid);
        var modification = signature.Modifications.Single();
        Assert.Equal(PdfModificationKind.FormFilling, modification.Kind);
        Assert.Equal("Name", modification.FieldName);

        PdfObject CreateValue(string text) => kind == "string" ? PdfString.FromText(text) : new PdfStream([], Encoding.ASCII.GetBytes(text));
    }

    [Theory]
    [InlineData("Comment", "Amount")]
    [InlineData("Amount", "Comment")]
    public void AnObjectOfSeveralFieldsIsLockedWhenOneOfThemIs(string firstName, string secondName)
    {
        using var certificate = CreateCertificate("rsa");
        var document = CreateDocument();
        document.Catalog[PdfNames.AcroForm] = document.Objects.Add(new PdfDictionary { [PdfName.Create("Fields")] = new PdfArray() });
        var font = document.Objects.Add(CreateFont("A"));
        var otherFont = document.Objects.Add(CreateFont("A"));
        AddFields(document, CreateField(firstName, font), CreateField(secondName, font), CreateField("Third", otherFont), CreateField("Fourth", otherFont));
        var signed = PdfSigner.Sign(document, new PdfSignatureOptions(certificate) { Certification = PdfCertificationLevel.FormFilling, FieldLock = new PdfFieldLock(PdfFieldLockAction.Include, ["Amount"]) });

        var signature = ChangeFont("Amount");
        Assert.False(signature.AreModificationsPermitted);
        Assert.False(signature.IsValid);
        Assert.Equal("Amount", signature.Modifications.Single().FieldName);

        // The fields that are not locked
        signature = ChangeFont("Third");
        Assert.True(signature.IsValid);
        Assert.Equal(PdfModificationKind.FormFilling, signature.Modifications.Single().Kind);

        PdfSignatureInfo ChangeFont(string fieldName)
        {
            var changed = PdfDocument.Open(signed);
            var fonts = GetField(changed, fieldName).Get<PdfDictionary>(PdfName.Create("AP"))!.Get<PdfStream>(PdfNames.N)!.Dictionary.Get<PdfDictionary>(PdfNames.Resources)!.Get<PdfDictionary>(PdfNames.Font)!;
            changed.Objects.Set((PdfReference)fonts[PdfName.Create("F1")]!, CreateFont("nine"));
            return PdfSignatureVerifier.Verify(SaveIncremental(changed)).Single();
        }

        static PdfDictionary CreateFont(string glyph) => new()
        {
            [PdfNames.Type] = PdfNames.Font,
            [PdfNames.Subtype] = PdfName.Create("Type1"),
            [PdfName.Create("BaseFont")] = PdfName.Create("Helvetica"),
            [PdfNames.Encoding] = new PdfDictionary { [PdfName.Create("Differences")] = new PdfArray(PdfInteger.Get(65), PdfName.Create(glyph)) },
        };

        PdfReference CreateField(string name, PdfReference fieldFont) => document.Objects.Add(new PdfDictionary
        {
            [PdfNames.Subtype] = PdfName.Create("Widget"),
            [PdfName.Create("FT")] = PdfName.Create("Tx"),
            [PdfName.Create("T")] = PdfString.FromText(name),
            [PdfNames.Rect] = PdfArray.FromNumbers(10, 10, 100, 30),
            [PdfName.Create("AP")] = new PdfDictionary
            {
                [PdfNames.N] = document.Objects.Add(new PdfStream(new PdfDictionary
                {
                    [PdfNames.Subtype] = PdfNames.Form,
                    [PdfNames.BBox] = PdfArray.FromNumbers(0, 0, 90, 20),
                    [PdfNames.Resources] = new PdfDictionary { [PdfNames.Font] = new PdfDictionary { [PdfName.Create("F1")] = fieldFont } },
                }, "BT /F1 12 Tf (A) Tj ET"u8)),
            },
        });
    }

    [Theory]
    [InlineData("Rect")]
    [InlineData("F")]
    [InlineData("A")]
    [InlineData("AA")]
    [InlineData("Ff")]
    [InlineData("DV")]
    [InlineData("Lock")]
    [InlineData("RemovedFromThePage")]
    [InlineData("AddedToThePage")]
    public void OtherChangesOfAFieldThanItsValueAreNotFormFilling(string change)
    {
        using var certificate = CreateCertificate("rsa");
        var document = CreateDocument();
        document.Form.AddTextField(document.Pages[0], "name", new PdfRectangle(60, 600, 260, 620), new PdfTextFieldOptions { Value = "Jane Doe" });
        var hidden = document.Form.AddTextField(document.Pages[0], "hidden", new PdfRectangle(0, 0, 595, 842));
        document.Pages[0].Dictionary.Get<PdfArray>(PdfNames.Annots)!.RemoveAt(1);
        Assert.NotNull(hidden.Reference);
        var certified = PdfSigner.Sign(PdfDocument.Open(document.ToByteArray()), new PdfSignatureOptions(certificate) { Certification = PdfCertificationLevel.FormFillingAndAnnotations });

        var changed = PdfDocument.Open(certified);
        var field = GetField(changed, "name");
        var action = new PdfDictionary { [PdfNames.S] = PdfName.Create("JavaScript"), [PdfName.Create("JS")] = PdfString.FromText("app.alert(1)") };
        var annotations = changed.Pages[0].Dictionary.Get<PdfArray>(PdfNames.Annots)!;
        switch (change)
        {
            case "Rect":
                field[PdfNames.Rect] = PdfArray.FromNumbers(0, 0, 595, 842);
                break;
            case "F":
                field[PdfNames.F] = PdfInteger.Get(2);
                break;
            case "A":
                field[PdfNames.A] = action;
                break;
            case "AA":
                field[PdfName.Create("AA")] = new PdfDictionary { [PdfName.Create("PO")] = changed.Objects.Add(action) };
                break;
            case "Ff":
                field[PdfName.Create("Ff")] = PdfInteger.Get(1);
                break;
            case "DV":
                field[PdfName.Create("DV")] = PdfString.FromText("999 EUR");
                break;
            case "Lock":
                field[PdfName.Create("Lock")] = new PdfDictionary();
                break;
            case "RemovedFromThePage":
                annotations.RemoveAt(0);
                break;
            case "AddedToThePage":
                annotations.Add(changed.Form.FindField("hidden")!.Reference!);
                break;
        }

        var signature = PdfSignatureVerifier.Verify(SaveIncremental(changed)).Single();
        Assert.True(signature.IsDocumentIntact);
        Assert.False(signature.AreModificationsPermitted);
        Assert.False(signature.IsValid);
        Assert.Contains(signature.Modifications, modification => modification.Kind is PdfModificationKind.Other && modification.FieldName == (change == "AddedToThePage" ? "hidden" : "name"));
    }

    [Fact]
    public async Task FillingAndSigningTheFieldsOfACertifiedFormIsPermitted()
    {
        using var certificate = CreateCertificate("rsa");
        using var authority = new TestTimestampAuthority(new DateTimeOffset(2026, 1, 2, 3, 4, 5, TimeSpan.Zero));
        using var httpClient = new HttpClient(authority);
        var document = CreateDocument();
        var page = document.Pages[0];
        document.Form.AddTextField(page, "text", new PdfRectangle(60, 600, 260, 620), new PdfTextFieldOptions { Value = "Jane Doe" });
        document.Form.AddTextField(page, "locked", new PdfRectangle(60, 570, 260, 590), new PdfTextFieldOptions { Value = "100 EUR" });
        document.Form.AddCheckBox(page, "check", new PdfRectangle(60, 540, 80, 560));
        document.Form.AddRadioButtons("radio", [new PdfRadioButton(page, new PdfRectangle(60, 510, 80, 530), "a"), new PdfRadioButton(page, new PdfRectangle(90, 510, 110, 530), "b")]);
        document.Form.AddComboBox(page, "combo", new PdfRectangle(60, 480, 260, 500), [new PdfChoiceOption("one", "One"), new PdfChoiceOption("two", "Two")]);
        document.Form.AddListBox(page, "list", new PdfRectangle(60, 420, 260, 470), [new PdfChoiceOption("one", "One"), new PdfChoiceOption("two", "Two")]);
        document.Form.AddSignatureField(page, "approval", new PdfRectangle(60, 300, 260, 360));
        var fieldLock = new PdfFieldLock(PdfFieldLockAction.Include, ["locked"]);
        var file = PdfSigner.Sign(PdfDocument.Open(document.ToByteArray()), new PdfSignatureOptions(certificate) { Certification = PdfCertificationLevel.FormFilling, FieldLock = fieldLock });

        var filled = PdfDocument.Open(file);
        filled.Form.FindField("text")!.Value = "John Doe";
        ((PdfCheckBoxField)filled.Form.FindField("check")!).IsChecked = true;
        filled.Form.FindField("radio")!.Value = "b";
        filled.Form.FindField("combo")!.Value = "two";
        filled.Form.FindField("list")!.Value = "one";
        file = SaveIncremental(filled);
        AssertIsValid(PdfModificationKind.FormFilling);

        file = PdfSigner.Sign(PdfDocument.Open(file), new PdfSignatureOptions(certificate) { FieldName = "approval" });
        AssertIsValid(PdfModificationKind.FormFilling, PdfModificationKind.Signature);

        file = PdfSigner.Sign(PdfDocument.Open(file), new PdfSignatureOptions(certificate) { Appearance = new PdfSignatureAppearance(0, new PdfRectangle(300, 300, 400, 360)) });
        var validationData = new PdfValidationData();
        validationData.CertificateRevocationLists.Add(CertificateRevocationList);
        file = PdfSigner.AddValidationData(PdfDocument.Open(file), validationData);
        file = await PdfSigner.TimestampAsync(PdfDocument.Open(file), new PdfTimestampOptions(new Uri("http://timestamp.example.com/")) { HttpClient = httpClient }, XunitCancellationToken);
        AssertIsValid(PdfModificationKind.ValidationData, PdfModificationKind.DocumentTimestamp, PdfModificationKind.FormFilling, PdfModificationKind.Signature);

        filled = PdfDocument.Open(file);
        filled.Form.FindField("locked")!.Value = "999 EUR";
        file = SaveIncremental(filled);
        Assert.False(PdfSignatureVerifier.Verify(file).Single(signature => signature.CertificationLevel is not null).IsValid);

        void AssertIsValid(params PdfModificationKind[] kinds)
        {
            var signature = PdfSignatureVerifier.Verify(file).Single(signature => signature.CertificationLevel is not null);
            Assert.True(signature.IsValid, signature.Error + string.Join(", ", signature.Modifications));
            Assert.Equal(kinds.Order(), signature.Modifications.Select(modification => modification.Kind).Distinct().Order());
        }
    }

    [Theory]
    [InlineData("Rect")]
    [InlineData("A")]
    [InlineData("SV")]
    public void SigningAFieldDoesNotAllowItsOtherChanges(string change)
    {
        using var certificate = CreateCertificate("rsa");
        var document = CreateDocument();
        document.Form.AddSignatureField(document.Pages[0], "approval", new PdfRectangle(60, 300, 260, 360));
        var certified = PdfSigner.Sign(PdfDocument.Open(document.ToByteArray()), new PdfSignatureOptions(certificate) { Certification = PdfCertificationLevel.FormFilling });
        var changed = PdfDocument.Open(certified);
        GetField(changed, "approval")[PdfName.Create(change)] = change == "Rect" ? PdfArray.FromNumbers(0, 0, 595, 842) : new PdfDictionary();

        var signed = PdfSigner.Sign(changed, new PdfSignatureOptions(certificate) { FieldName = "approval" });

        Assert.False(PdfSignatureVerifier.Verify(signed).Single(signature => signature.CertificationLevel is not null).AreModificationsPermitted);
    }

    [Theory]
    [InlineData("SecurityStore")]
    [InlineData("SecurityStoreArray")]
    [InlineData("DocumentTimestamp")]
    public async Task AnAnnotationReachableFromValidationDataIsAnAnnotation(string attack)
    {
        // The validation data and the document time stamps are allowed by every certification level, the annotations they reference are not
        using var certificate = CreateCertificate("rsa");
        using var authority = new TestTimestampAuthority(new DateTimeOffset(2026, 1, 2, 3, 4, 5, TimeSpan.Zero));
        using var httpClient = new HttpClient(authority);
        var certified = PdfSigner.Sign(CreateDocument(), new PdfSignatureOptions(certificate) { Certification = PdfCertificationLevel.NoChanges });
        if (attack == "DocumentTimestamp")
        {
            certified = await PdfSigner.TimestampAsync(PdfDocument.Open(certified), new PdfTimestampOptions(new Uri("http://timestamp.example.com/")) { HttpClient = httpClient }, XunitCancellationToken);
        }

        var changed = PdfDocument.Open(certified);
        var appearance = changed.Objects.Add(new PdfStream(new PdfDictionary
        {
            [PdfNames.Type] = PdfNames.XObject,
            [PdfNames.Subtype] = PdfNames.Form,
            [PdfNames.BBox] = PdfArray.FromNumbers(0, 0, 595, 842),
        }, "1 0 0 rg 0 0 595 842 re f"u8));
        var annotation = changed.Objects.Add(new PdfDictionary
        {
            [PdfNames.Type] = PdfNames.Annot,
            [PdfNames.Subtype] = PdfName.Create("Square"),
            [PdfNames.Rect] = PdfArray.FromNumbers(0, 0, 595, 842),
            [PdfName.Create("AP")] = new PdfDictionary { [PdfNames.N] = appearance },
        });
        switch (attack)
        {
            case "SecurityStore":
                changed.Catalog[PdfName.Create("DSS")] = changed.Objects.Add(new PdfDictionary { [PdfName.Create("Certs")] = new PdfArray(), [PdfName.Create("Foo")] = annotation });
                break;

            case "SecurityStoreArray":
                changed.Catalog[PdfName.Create("DSS")] = changed.Objects.Add(new PdfDictionary { [PdfName.Create("Certs")] = new PdfArray(appearance, annotation) });
                break;

            case "DocumentTimestamp":
                GetField(changed, "Signature2").Get<PdfDictionary>(PdfName.Create("V"))![PdfName.Create("Foo")] = annotation;
                break;
        }

        changed.Pages[0].Dictionary.Get<PdfArray>(PdfNames.Annots)!.Add(annotation);
        var signature = PdfSignatureVerifier.Verify(SaveIncremental(changed))[0];
        Assert.True(signature.IsDocumentIntact);
        Assert.False(signature.AreModificationsPermitted);
        Assert.False(signature.IsValid);
    }

    [Fact]
    public async Task TheAppearanceOfADocumentTimestampIsNotValidationData()
    {
        // A document time stamp is allowed by every certification level, a visible one is not
        using var certificate = CreateCertificate("rsa");
        using var authority = new TestTimestampAuthority(new DateTimeOffset(2026, 1, 2, 3, 4, 5, TimeSpan.Zero));
        using var httpClient = new HttpClient(authority);
        var certified = PdfSigner.Sign(CreateDocument(), new PdfSignatureOptions(certificate) { Certification = PdfCertificationLevel.NoChanges });
        var timestamped = await PdfSigner.TimestampAsync(PdfDocument.Open(certified), new PdfTimestampOptions(new Uri("http://timestamp.example.com/")) { HttpClient = httpClient }, XunitCancellationToken);
        Assert.True(PdfSignatureVerifier.Verify(timestamped)[0].IsValid);

        var changed = PdfDocument.Open(timestamped);
        var widget = GetField(changed, "Signature2");
        var appearance = changed.Objects.Add(new PdfStream(new PdfDictionary
        {
            [PdfNames.Type] = PdfNames.XObject,
            [PdfNames.Subtype] = PdfNames.Form,
            [PdfNames.BBox] = PdfArray.FromNumbers(0, 0, 595, 842),
        }, "1 0 0 rg 0 0 595 842 re f"u8));
        widget[PdfNames.Rect] = PdfArray.FromNumbers(0, 0, 595, 842);
        widget[PdfName.Create("AP")] = new PdfDictionary { [PdfNames.N] = appearance };

        var signature = PdfSignatureVerifier.Verify(SaveIncremental(changed))[0];
        Assert.True(signature.IsDocumentIntact);
        Assert.False(signature.AreModificationsPermitted);
        Assert.False(signature.IsValid);
    }

    [Theory]
    [InlineData(4, false)]
    [InlineData(4 | 32, false)] // Print and NoView: the widget is printed
    [InlineData(32 | 256, false)] // ToggleNoView: the widget is shown when the user points at it
    [InlineData(32, true)]
    [InlineData(2, true)]
    [InlineData(2 | 4, true)]
    public async Task ADocumentTimestampThatIsShownOrPrintedIsASignature(int flags, bool isPermitted)
    {
        using var certificate = CreateCertificate("rsa");
        using var authority = new TestTimestampAuthority(new DateTimeOffset(2026, 1, 2, 3, 4, 5, TimeSpan.Zero));
        using var httpClient = new HttpClient(authority);
        var certified = PdfSigner.Sign(CreateDocument(), new PdfSignatureOptions(certificate) { Certification = PdfCertificationLevel.NoChanges });
        var timestamped = await PdfSigner.TimestampAsync(PdfDocument.Open(certified), new PdfTimestampOptions(new Uri("http://timestamp.example.com/")) { HttpClient = httpClient }, XunitCancellationToken);
        var changed = PdfDocument.Open(timestamped);
        var widget = GetField(changed, "Signature2");
        widget[PdfNames.F] = PdfInteger.Get(flags);
        widget[PdfNames.Rect] = PdfArray.FromNumbers(0, 0, 595, 842);
        widget[PdfName.Create("AP")] = new PdfDictionary
        {
            [PdfNames.N] = changed.Objects.Add(new PdfStream(new PdfDictionary { [PdfNames.Subtype] = PdfNames.Form, [PdfNames.BBox] = PdfArray.FromNumbers(0, 0, 595, 842) }, "1 g 0 0 595 842 re f"u8)),
        };

        var signature = PdfSignatureVerifier.Verify(SaveIncremental(changed))[0];
        Assert.True(signature.IsDocumentIntact);
        Assert.Equal(isPermitted, signature.AreModificationsPermitted);
        Assert.Equal(isPermitted, signature.IsValid);

        // The time stamp does not cover the appearance that its field has now: the field is not signed
        Assert.Equal(isPermitted ? PdfModificationKind.DocumentTimestamp : PdfModificationKind.Other, signature.Modifications.Single(modification => modification.ObjectNumber == PdfDocument.Open(timestamped).Form.FindField("Signature2")!.Reference!.ObjectNumber).Kind);
    }

    [Fact]
    public void ModificationsAfterASignatureAreReported()
    {
        using var certificate = CreateCertificate("rsa");
        var signed = PdfSigner.Sign(CreateDocument(), new PdfSignatureOptions(certificate));

        // Nothing changed: the same objects saved again are not changes
        var unchanged = PdfDocument.Open(signed);
        unchanged.Catalog[PdfNames.Type] = PdfNames.Catalog;
        Assert.Empty(PdfSignatureVerifier.Verify(SaveIncremental(unchanged)).Single().Modifications);

        var second = PdfSigner.Sign(PdfDocument.Open(signed), new PdfSignatureOptions(certificate));
        var modifications = PdfSignatureVerifier.Verify(second)[0].Modifications;
        Assert.NotEmpty(modifications);
        Assert.All(modifications, modification => Assert.Equal(PdfModificationKind.Signature, modification.Kind));
        Assert.Contains(modifications, modification => modification.IsNewObject && modification.FieldName == "Signature2");

        var information = PdfDocument.Open(signed);
        information.Information.Title = "Changed";
        Assert.Equal([PdfModificationKind.Other], PdfSignatureVerifier.Verify(SaveIncremental(information)).Single().Modifications.Select(modification => modification.Kind).Distinct());
    }

    [Theory]
    [InlineData("SHA256")]
    [InlineData("SHA512")]
    public void RsaPssSignaturesAreCreatedAndVerified(string hashAlgorithm)
    {
        using var certificate = CreateCertificate("rsa");
        var signed = PdfSigner.Sign(CreateDocument(), new PdfSignatureOptions(certificate) { HashAlgorithm = new HashAlgorithmName(hashAlgorithm), RsaSignaturePadding = RSASignaturePadding.Pss });

        var signature = PdfSignatureVerifier.Verify(signed).Single();
        Assert.True(signature.IsValid, signature.Error);

        // RSASSA-PSS (RFC 4055), checked by SignedCms with the signed bytes
        var cms = DecodeWithContent(signed, signature);
        Assert.Equal("1.2.840.113549.1.1.10", cms.SignerInfos[0].SignatureAlgorithm.Value);
        cms.CheckSignature(verifySignatureOnly: true);

        using var ecdsa = CreateCertificate("ecdsa");
        Assert.Throws<ArgumentException>(() => PdfSigner.Sign(CreateDocument(), new PdfSignatureOptions(ecdsa) { RsaSignaturePadding = RSASignaturePadding.Pss }));
    }

    [Fact]
    public void TheSigningCertificateAttributeIsChecked()
    {
        // Two certificates of the same key: the signature is valid for both, the ESS attribute names the first one
        using var key = RSA.Create(2048);
        var now = DateTimeOffset.UtcNow;
        using var first = new CertificateRequest("CN=First", key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1).CreateSelfSigned(now.AddDays(-1), now.AddYears(1));
        using var substitute = new CertificateRequest("CN=Substitute", key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1).CreateSelfSigned(now.AddDays(-1), now.AddYears(1));
        var signed = PdfSigner.Sign(CreateDocument(), new PdfSignatureOptions(first));
        Assert.True(PdfSignatureVerifier.Verify(signed).Single().IsSigningCertificateValid);

        var substituted = ReplaceSignature(signed, content =>
        {
            var cms = new SignedCms(new ContentInfo(content), detached: true);
            var signer = new CmsSigner(substitute) { DigestAlgorithm = new Oid("2.16.840.1.101.3.4.2.1"), IncludeOption = X509IncludeOption.EndCertOnly };
            signer.SignedAttributes.Add(new AsnEncodedData("1.2.840.113549.1.9.16.2.47", EncodeSigningCertificateV2(first)));
            cms.ComputeSignature(signer, silent: true);
            return cms.Encode();
        });

        var signature = PdfSignatureVerifier.Verify(substituted).Single();
        Assert.True(signature.IsDocumentIntact);
        Assert.True(signature.IsSignatureValid);
        Assert.False(signature.IsSigningCertificateValid);
        Assert.False(signature.IsValid);
        Assert.Equal(substitute.Thumbprint, signature.Certificate!.Thumbprint);

        // A PAdES signature without the attribute is not valid
        var withoutAttribute = ReplaceSignature(signed, content => SignWithAttributes(content, first, includeSigningTime: true));
        signature = PdfSignatureVerifier.Verify(withoutAttribute).Single();
        Assert.True(signature.IsSignatureValid);
        Assert.False(signature.IsSigningCertificateValid);
    }

    [Fact]
    public void ASignatureHasOneSigner()
    {
        using var certificate = CreateCertificate("rsa");
        using var other = CreateCertificate("ecdsa");
        var signed = PdfSigner.Sign(CreateDocument(), new PdfSignatureOptions(certificate));

        var twoSigners = ReplaceSignature(signed, content =>
        {
            var cms = new SignedCms(new ContentInfo(content), detached: true);
            cms.ComputeSignature(new CmsSigner(certificate), silent: true);
            cms.ComputeSignature(new CmsSigner(other), silent: true);
            return cms.Encode();
        });

        var signature = PdfSignatureVerifier.Verify(twoSigners).Single();
        Assert.Contains("2 signers", signature.Error, StringComparison.Ordinal);
        Assert.False(signature.IsValid);
    }

    [Fact]
    public async Task EveryTimestampOfASignatureIsChecked()
    {
        using var certificate = CreateCertificate("rsa");
        using var authority = new TestTimestampAuthority(new DateTimeOffset(2026, 1, 2, 3, 4, 5, TimeSpan.Zero));
        using var httpClient = new HttpClient(authority);
        var signed = await PdfSigner.SignAsync(CreateDocument(), new PdfSignatureOptions(certificate) { TimestampAuthority = new Uri("http://timestamp.example.com/"), HttpClient = httpClient }, XunitCancellationToken);
        var signature = PdfSignatureVerifier.Verify(signed).Single();
        var cms = DecodeWithContent(signed, signature);
        var valid = cms.SignerInfos[0].UnsignedAttributes[0].Values[0].RawData;

        // A second valid token, and a token of other data: the invalid one is not hidden by the valid ones
        var invalid = await RequestTokenAsync(httpClient, SHA256.HashData("other data"u8));
        Assert.True(PdfSignatureVerifier.Verify(AddTimestamps(signed, signature, valid)).Single().IsTimestampValid);
        var withInvalid = PdfSignatureVerifier.Verify(AddTimestamps(signed, signature, invalid)).Single();
        Assert.False(withInvalid.IsTimestampValid);
        Assert.False(withInvalid.IsValid);
        Assert.Equal(authority.Time, withInvalid.TimestampTime);

        static byte[] AddTimestamps(byte[] signed, PdfSignatureInfo signature, byte[] token)
        {
            var cms = DecodeWithContent(signed, signature);
            cms.SignerInfos[0].AddUnsignedAttribute(new AsnEncodedData("1.2.840.113549.1.9.16.2.14", token));
            var encoded = cms.Encode();
            return ReplaceSignature(signed, _ => encoded);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void DetachedSignaturesWithAndWithoutSignedAttributesAreVerified(bool signedAttributes)
    {
        using var certificate = CreateCertificate("rsa");
        var signed = PdfSigner.Sign(CreateDocument(), new PdfSignatureOptions(certificate));

        // adbe.pkcs7.detached has the same length as ETSI.CAdES.detached: the offsets do not change
        var pkcs7 = Encoding.Latin1.GetBytes(Encoding.Latin1.GetString(signed).Replace("/ETSI.CAdES.detached", "/adbe.pkcs7.detached", StringComparison.Ordinal));
        var replaced = ReplaceSignature(pkcs7, content =>
        {
            if (signedAttributes)
                return SignWithAttributes(content, certificate, includeSigningTime: true);

            var cms = new SignedCms(new ContentInfo(content), detached: true);
            cms.ComputeSignature(new CmsSigner(certificate) { DigestAlgorithm = new Oid("2.16.840.1.101.3.4.2.1") }, silent: true);
            Assert.Empty(cms.SignerInfos[0].SignedAttributes);
            return cms.Encode();
        });

        var signature = PdfSignatureVerifier.Verify(replaced).Single();
        Assert.Equal("adbe.pkcs7.detached", signature.SubFilter);
        Assert.True(signature.IsValid, signature.Error);
        Assert.Null(signature.IsSigningCertificateValid);

        // A byte of the signed content
        var tampered = (byte[])replaced.Clone();
        tampered[Encoding.Latin1.GetString(tampered).IndexOf("%%EOF", StringComparison.Ordinal) + 1] = (byte)'X';
        signature = PdfSignatureVerifier.Verify(tampered).Single();
        Assert.False(signature.IsDocumentIntact);
        Assert.False(signature.IsValid);
    }

    [Theory]
    [InlineData("bytes that are not in the file", false)]
    [InlineData("", true)]
    [InlineData(null, true)]
    public void ADetachedSignatureHasNoEncapsulatedContent(string? encapsulated, bool isValid)
    {
        // Without signed attributes, the signature is computed on the encapsulated content followed by the bytes of the file
        using var certificate = CreateCertificate("rsa");
        var signed = PdfSigner.Sign(CreateDocument(), new PdfSignatureOptions(certificate));
        var pkcs7 = Encoding.Latin1.GetBytes(Encoding.Latin1.GetString(signed).Replace("/ETSI.CAdES.detached", "/adbe.pkcs7.detached", StringComparison.Ordinal));
        var replaced = ReplaceSignature(pkcs7, content =>
        {
            var cms = new SignedCms(new ContentInfo([.. Encoding.ASCII.GetBytes(encapsulated ?? ""), .. content]), detached: true);
            cms.ComputeSignature(new CmsSigner(certificate) { DigestAlgorithm = new Oid("2.16.840.1.101.3.4.2.1") }, silent: true);
            return encapsulated is null ? cms.Encode() : Encapsulate(cms.Encode(), Encoding.ASCII.GetBytes(encapsulated));
        });

        var signature = PdfSignatureVerifier.Verify(replaced).Single();
        Assert.Equal(isValid, signature.IsValid);
        Assert.Equal(isValid, signature.Error is null);

        // A later revision does not change the result
        var updated = PdfDocument.Open(replaced);
        updated.Information.Title = "Updated";
        signature = PdfSignatureVerifier.Verify(SaveIncremental(updated)).Single();
        Assert.Equal(isValid, signature.IsValid);
        Assert.Equal(isValid, signature.Error is null);

        // ContentInfo > SignedData > version, digestAlgorithms, encapContentInfo (RFC 5652, 5.1)
        static byte[] Encapsulate(byte[] encoded, byte[] content)
        {
            var contentInfo = new AsnReader(encoded, AsnEncodingRules.BER).ReadSequence();
            var contentType = contentInfo.ReadObjectIdentifier();
            var explicitTag = new Asn1Tag(TagClass.ContextSpecific, 0, isConstructed: true);
            var signedData = contentInfo.ReadSequence(explicitTag).ReadSequence();
            var writer = new AsnWriter(AsnEncodingRules.DER);
            using (writer.PushSequence())
            {
                writer.WriteObjectIdentifier(contentType);
                using (writer.PushSequence(explicitTag))
                using (writer.PushSequence())
                {
                    writer.WriteEncodedValue(signedData.ReadEncodedValue().Span);
                    writer.WriteEncodedValue(signedData.ReadEncodedValue().Span);
                    using (writer.PushSequence())
                    {
                        writer.WriteObjectIdentifier(signedData.ReadSequence().ReadObjectIdentifier());
                        using (writer.PushSequence(explicitTag))
                        {
                            writer.WriteOctetString(content);
                        }
                    }

                    while (signedData.HasData)
                    {
                        writer.WriteEncodedValue(signedData.ReadEncodedValue().Span);
                    }
                }
            }

            return writer.Encode();
        }
    }

    [Fact]
    public void SignaturesThatAreNotValidDoNotOpenTheirRevisions()
    {
        // Each signature covers another length of the file, and has the bytes of the same CMS signature
        using var certificate = CreateCertificate("rsa");
        var source = PdfSigner.Sign(CreateDocument(), new PdfSignatureOptions(certificate));
        var contents = Convert.ToHexString(GetSignatureDictionary(source).Get<PdfString>(PdfNames.Contents)!.Span).TrimEnd('0') + "00";
        const int Count = 400;
        var builder = new StringBuilder("%PDF-2.0\n");
        var offsets = new List<int>();
        AddObject("<< /Type /Catalog /Pages 2 0 R /AcroForm << /Fields [" + string.Join(' ', Enumerable.Range(0, Count).Select(index => Invariant($"{4 + index} 0 R"))) + "] >> >>");
        AddObject("<< /Type /Pages /Kids [3 0 R] /Count 1 >>");
        AddObject("<< /Type /Page /Parent 2 0 R /MediaBox [0 0 100 100] >>");
        const int LengthPlaceholder = 1_000_000;
        for (var i = 0; i < Count; i++)
        {
            var start = builder.Length + Invariant($"{offsets.Count + 1} 0 obj\n<< /FT /Sig /T (S{i:D3}) /V << /Type /Sig /Filter /Adobe.PPKLite /SubFilter /adbe.pkcs7.detached /ByteRange [0 0000000 0000000 0000000] /Contents ").Length;
            var end = start + contents.Length + 2;
            AddObject(Invariant($"<< /FT /Sig /T (S{i:D3}) /V << /Type /Sig /Filter /Adobe.PPKLite /SubFilter /adbe.pkcs7.detached /ByteRange [0 {start:D7} {end:D7} {LengthPlaceholder + i:D7}] /Contents <{contents}> >> >>"));
        }

        var xref = builder.Length;
        builder.Append(Invariant($"xref\n0 {offsets.Count + 1}\n0000000000 65535 f \n"));
        foreach (var offset in offsets)
        {
            builder.Append(Invariant($"{offset:D10} 00000 n \n"));
        }

        builder.Append(Invariant($"trailer\n<< /Size {offsets.Count + 1} /Root 1 0 R >>\nstartxref\n{xref}\n%%EOF\n"));
        var text = builder.ToString();
        for (var i = 0; i < Count; i++)
        {
            // The ranges end at different bytes of the end of the file
            var marker = Invariant($" {LengthPlaceholder + i:D7}]");
            var index = text.IndexOf(marker, StringComparison.Ordinal);
            var end = int.Parse(text.AsSpan(index - 7, 7), NumberStyles.None, CultureInfo.InvariantCulture);
            text = string.Concat(text.AsSpan(0, index), Invariant($" {text.Length - end - i - 1:D7}]"), text.AsSpan(index + marker.Length));
        }

        var file = Encoding.Latin1.GetBytes(text);
        var before = GC.GetAllocatedBytesForCurrentThread();
        var signatures = PdfSignatureVerifier.Verify(file);
        var allocated = GC.GetAllocatedBytesForCurrentThread() - before;

        Assert.HasCount(Count, signatures);
        Assert.All(signatures, signature =>
        {
            Assert.Null(signature.Error);
            Assert.False(signature.CoversWholeDocument);
            Assert.False(signature.IsDocumentIntact);
            Assert.False(signature.AreModificationsPermitted);
            Assert.False(signature.IsValid);
        });
        Assert.True(allocated < 200L * file.Length, Invariant($"{allocated} bytes are allocated for a file of {file.Length} bytes"));

        void AddObject(string value)
        {
            offsets.Add(builder.Length);
            builder.Append(Invariant($"{offsets.Count} 0 obj\n{value}\nendobj\n"));
        }

        static string Invariant(FormattableString value) => FormattableString.Invariant(value);
    }

    [Fact]
    [SuppressMessage("Security", "CA5394:Do not use insecure randomness", Justification = "Generating test inputs, and the fixed seed keeps the cases reproducible.")]
    public void SigningDoesNotCopyTheFileSeveralTimes()
    {
        using var certificate = CreateCertificate("rsa");
        var document = CreateDocument();
        var attachment = new byte[16 * 1024 * 1024];
        new Random(1).NextBytes(attachment);
        document.Catalog[PdfName.Create("Test")] = document.Objects.Add(new PdfStream([], attachment));
        var file = document.ToByteArray();

        // The first signature loads what the others share
        PdfSigner.Sign(CreateDocument(), new PdfSignatureOptions(certificate));
        var signed = Measure(() => PdfSigner.Sign(PdfDocument.Open(file), new PdfSignatureOptions(certificate)));
        Assert.True(PdfSignatureVerifier.Verify(signed).Single().IsValid);
        var validationData = new PdfValidationData();
        validationData.CertificateRevocationLists.Add(CertificateRevocationList);
        var extended = Measure(() => PdfSigner.AddValidationData(PdfDocument.Open(signed), validationData));
        Assert.True(PdfSignatureVerifier.Verify(extended).Single().IsValid);
        Assert.True(file.AsSpan().SequenceEqual(extended.AsSpan(0, file.Length)));

        static byte[] Measure(Func<byte[]> action)
        {
            var before = GC.GetAllocatedBytesForCurrentThread();
            var result = action();
            var allocated = GC.GetAllocatedBytesForCurrentThread() - before;
            Assert.True(allocated < 2L * result.Length, $"{allocated} bytes are allocated for a file of {result.Length} bytes");
            return result;
        }
    }

    [Fact]
    public void Example_VisibleSignature()
    {
        using var certificate = CreateCertificate("rsa");
        var document = CreateDocument();

        #region PdfSigning_VisibleSignature
        // The widget is shown on the first page, at the bottom left; the drawing is in the coordinates of the rectangle
        var options = new PdfSignatureOptions(certificate)
        {
            Reason = "I approve this contract",
            Appearance = new PdfSignatureAppearance(pageIndex: 0, PdfRectangle.FromSize(60, 60, 200, 50))
            {
                Draw = builder => builder
                    .DrawText("Signed by Alice", PdfFont.GetStandardFont(PdfStandardFont.Helvetica), 12, 8, 30)
                    .DrawText("I approve this contract", PdfFont.GetStandardFont(PdfStandardFont.Helvetica), 9, 8, 12),
            },
        };
        var signed = PdfSigner.Sign(document, options);
        #endregion

        Assert.True(PdfSignatureVerifier.Verify(signed).Single().IsValid);
        var widget = GetField(PdfDocument.Open(signed), "Signature1");
        Assert.Equal(new PdfRectangle(60, 60, 260, 110), PdfRectangle.TryRead(widget.Get<PdfArray>(PdfNames.Rect), out var rectangle) ? rectangle : default);
        var appearance = widget.Get<PdfDictionary>(PdfName.Create("AP"))!.Get<PdfStream>(PdfNames.N)!;
        Assert.Contains("Signed by Alice", Encoding.Latin1.GetString(appearance.GetDecodedData()), StringComparison.Ordinal);

        Assert.Throws<ArgumentException>(() => PdfSigner.Sign(CreateDocument(), new PdfSignatureOptions(certificate) { Appearance = new PdfSignatureAppearance(3, PdfRectangle.FromSize(0, 0, 10, 10)) }));
        Assert.Throws<ArgumentOutOfRangeException>(() => new PdfSignatureAppearance(0, new PdfRectangle(0, 0, 0, 10)));
    }

    [Fact]
    public void Example_DefaultSignatureAppearance()
    {
        using var certificate = CreateCertificate("rsa");
        var document = CreateDocument();
        using var bitmap = Image.ImportPixelData<Rgba32>([new Rgba32(255, 0, 0, 255), new Rgba32(255, 0, 0, 255)], 2, 1);
        var image = PdfImage.FromImage(bitmap);

        #region PdfSigning_DefaultAppearance
        // Without a drawing, the library draws the name of the signer, the date, the reason and the location, and the image at their left
        var options = new PdfSignatureOptions(certificate)
        {
            Reason = "I approve this contract",
            Location = "Paris",
            SigningTime = new DateTimeOffset(2026, 1, 2, 3, 4, 5, TimeSpan.Zero),
            Appearance = new PdfSignatureAppearance(pageIndex: 0, PdfRectangle.FromSize(60, 60, 200, 50))
            {
                Image = image, // Such as PdfImage.Load("signature.png")
            },
        };
        var signed = PdfSigner.Sign(document, options);
        #endregion

        var signature = PdfSignatureVerifier.Verify(signed).Single();
        Assert.True(signature.IsValid, signature.Error);
        Assert.True(signature.CoversWholeDocument);

        var signedDocument = PdfDocument.Open(signed);
        var widget = GetField(signedDocument, "Signature1");
        Assert.Equal(new PdfRectangle(60, 60, 260, 110), PdfRectangle.TryRead(widget.Get<PdfArray>(PdfNames.Rect), out var rectangle) ? rectangle : default);
        Assert.Equal(4, widget.Get<PdfInteger>(PdfName.Create("F"))!.Value & 4); // Print (12.5.3)
        var annotations = signedDocument.Pages[0].Dictionary.Get<PdfArray>(PdfNames.Annots)!;
        Assert.Contains(annotations, item => ReferenceEquals(PdfReference.ResolveIfReference(item), widget));

        var appearance = widget.Get<PdfDictionary>(PdfName.Create("AP"))!.Get<PdfStream>(PdfNames.N)!;
        Assert.Equal(new PdfRectangle(0, 0, 200, 50), PdfRectangle.TryRead(appearance.Dictionary.Get<PdfArray>(PdfName.Create("BBox")), out var box) ? box : default);
        var content = Encoding.Latin1.GetString(appearance.GetDecodedData());
        Assert.Contains("(Digitally signed by RSA signer)", content, StringComparison.Ordinal);
        Assert.Contains("(Date: 2026-01-02 03:04:05 +00:00)", content, StringComparison.Ordinal);
        Assert.Contains("(Reason: I approve this contract)", content, StringComparison.Ordinal);
        Assert.Contains("(Location: Paris)", content, StringComparison.Ordinal);
        Assert.Contains(" Do", content, StringComparison.Ordinal);

        // The image fills the left 40% of the rectangle (2:1, centered vertically), the text is at its right
        using var page = PdfRenderer.RenderPage(signedDocument.Pages[0], new PdfRenderOptions { Dpi = 72, UseSystemFonts = false });
        var red = page.Frames[0][100, page.Height - 1 - 85];
        Assert.True(red.R > 200 && red.G < 50 && red.B < 50, $"The pixel is ({red.R}, {red.G}, {red.B})");
        Assert.True(CountDarkPixels(page, 145, 62, 258, 108) > 50);
        Assert.Equal(0, CountDarkPixels(page, 270, 50, 400, 120));

        static int CountDarkPixels(Image<Rgba32> image, int left, int bottom, int right, int top)
        {
            var count = 0;
            for (var y = bottom; y < top; y++)
            {
                for (var x = left; x < right; x++)
                {
                    var pixel = image.Frames[0][x, image.Height - 1 - y];
                    if (pixel.R < 128 && pixel.G < 128 && pixel.B < 128)
                    {
                        count++;
                    }
                }
            }

            return count;
        }
    }

    [Fact]
    public void DefaultSignatureAppearanceLayout()
    {
        using var certificate = CreateCertificate("rsa");

        // The name of the options replaces the name of the certificate; the text shrinks to fit the rectangle
        var small = GetAppearanceContent(PdfSigner.Sign(CreateDocument(), new PdfSignatureOptions(certificate)
        {
            SignerName = "Alice",
            Reason = "A long reason that does not fit on one line of a small rectangle",
            Appearance = new PdfSignatureAppearance(0, PdfRectangle.FromSize(10, 10, 80, 40)),
        }));
        Assert.Contains("(Digitally signed by", small, StringComparison.Ordinal);
        Assert.Contains("Alice", small, StringComparison.Ordinal);
        Assert.DoesNotContain("RSA signer", small, StringComparison.Ordinal);
        Assert.DoesNotContain("Location", small, StringComparison.Ordinal);
        Assert.DoesNotContain(" 10 Tf", small, StringComparison.Ordinal);

        // A font size of the options; a rectangle taller than wide puts the image above the text
        using var bitmap = Image.ImportPixelData<Rgba32>([new Rgba32(0, 0, 255, 255)], 1, 1);
        var tall = GetAppearanceContent(PdfSigner.Sign(CreateDocument(), new PdfSignatureOptions(certificate)
        {
            Appearance = new PdfSignatureAppearance(0, PdfRectangle.FromSize(10, 10, 100, 200)) { FontSize = 7, Image = PdfImage.FromImage(bitmap) },
        }));
        Assert.Contains(" 7 Tf", tall, StringComparison.Ordinal);
        Assert.Contains("76.8 0 0 76.8 11.6 119.2 cm", tall, StringComparison.Ordinal);

        // A drawing that draws nothing is an empty appearance
        Assert.Equal("", GetAppearanceContent(PdfSigner.Sign(CreateDocument(), new PdfSignatureOptions(certificate)
        {
            Appearance = new PdfSignatureAppearance(0, PdfRectangle.FromSize(10, 10, 100, 50)) { Draw = _ => { } },
        })));

        // Helvetica cannot show Cyrillic: the default layout needs a font that has the characters
        var exception = Assert.Throws<ArgumentException>(() => PdfSigner.Sign(CreateDocument(), new PdfSignatureOptions(certificate)
        {
            SignerName = "\u0410\u043B\u0438\u0441\u0430",
            Appearance = new PdfSignatureAppearance(0, PdfRectangle.FromSize(10, 10, 100, 50)),
        }));
        Assert.Contains(nameof(PdfSignatureAppearance.Font), exception.Message, StringComparison.Ordinal);
        Assert.Throws<ArgumentOutOfRangeException>(() => new PdfSignatureAppearance(0, PdfRectangle.FromSize(0, 0, 10, 10)) { FontSize = -1 });

        static string GetAppearanceContent(byte[] signed)
        {
            Assert.True(PdfSignatureVerifier.Verify(signed).Single().IsValid);
            var widget = GetField(PdfDocument.Open(signed), "Signature1");
            return Encoding.Latin1.GetString(widget.Get<PdfDictionary>(PdfName.Create("AP"))!.Get<PdfStream>(PdfNames.N)!.GetDecodedData());
        }
    }

    [Fact]
    public async Task Example_DocumentTimestamp()
    {
        using var certificate = CreateCertificate("rsa");
        using var authority = new TestTimestampAuthority(new DateTimeOffset(2026, 1, 2, 3, 4, 5, TimeSpan.Zero));
        using var httpClient = new HttpClient(authority);
        var signedFile = PdfSigner.Sign(CreateDocument(), new PdfSignatureOptions(certificate) { Certification = PdfCertificationLevel.NoChanges });

        #region PdfSigning_LongTermValidation
        // PAdES B-LT: the certificates and the revocation evidence that validate the signatures, in the document security store
        var validationData = new PdfValidationData();
        validationData.Certificates.Add(authority.Certificate);
        validationData.CertificateRevocationLists.Add(CertificateRevocationList);
        var withValidationData = PdfSigner.AddValidationData(PdfDocument.Open(signedFile), validationData);

        // PAdES B-LTA: a document time stamp protects the validation data
        var timestamped = await PdfSigner.TimestampAsync(PdfDocument.Open(withValidationData), new PdfTimestampOptions(new Uri("http://timestamp.example.com/"))
        {
            HttpClient = httpClient,
        }, XunitCancellationToken);
        #endregion

        var signatures = PdfSignatureVerifier.Verify(timestamped);
        Assert.HasCount(2, signatures);
        Assert.All(signatures, signature => Assert.True(signature.IsValid, signature.Error));
        Assert.True(signatures[1].IsDocumentTimestamp);
        Assert.Equal(authority.Time, signatures[1].TimestampTime);
        Assert.True(signatures[1].CoversWholeDocument);

        // The certification forbids changes, but not validation data and document time stamps
        Assert.True(signatures[0].AreModificationsPermitted);
        Assert.Equal([PdfModificationKind.ValidationData, PdfModificationKind.DocumentTimestamp], signatures[0].Modifications.Select(modification => modification.Kind).Distinct().Order());

        var data = PdfSignatureVerifier.GetValidationData(timestamped);
        Assert.Contains(authority.Certificate.Thumbprint, data.Certificates.Select(item => item.Thumbprint));
        Assert.Contains(certificate.Thumbprint, data.Certificates.Select(item => item.Thumbprint));
        Assert.Equal([CertificateRevocationList], data.CertificateRevocationLists);

        // The data the store has is not added again
        var again = PdfSigner.AddValidationData(PdfDocument.Open(timestamped), validationData);
        Assert.HasCount(data.Certificates.Count, PdfSignatureVerifier.GetValidationData(again).Certificates);
        Assert.Single(PdfSignatureVerifier.GetValidationData(again).CertificateRevocationLists);
    }

    [Fact]
    public async Task Example_DownloadValidationData()
    {
        using var pki = new TestCertificateAuthority();
        using var authority = new TestTimestampAuthority(DateTimeOffset.UtcNow);
        using var timestampClient = new HttpClient(authority);
        var signedFile = await PdfSigner.SignAsync(CreateDocument(), new PdfSignatureOptions(pki.Signer)
        {
            TimestampAuthority = new Uri("http://timestamp.example.com/"),
            HttpClient = timestampClient,
        }, XunitCancellationToken);
        var trustedRoot = pki.Root;
        var httpClient = new HttpClient(pki, disposeHandler: false);

        #region PdfSigning_DownloadValidationData
        // PAdES B-LT: the chains of the signatures are completed, and the missing revocation evidence is downloaded
        // from the addresses of the certificates (OCSP responders, revocation lists, issuers)
        var options = new PdfValidationDataOptions
        {
            DownloadMissingData = true,
            HttpClient = httpClient,
            IncludeVri = true,
        };
        options.Certificates.Add(trustedRoot);
        var withValidationData = await PdfSigner.AddValidationDataAsync(PdfDocument.Open(signedFile), options, XunitCancellationToken);
        #endregion

        httpClient.Dispose();
        Assert.Equal(["GET " + TestCertificateAuthority.IntermediateUri, "POST " + TestCertificateAuthority.OcspUri, "GET " + TestCertificateAuthority.RootCrlUri], pki.Requests);

        // The OCSP request identifies the signer by its serial number and by the digests of the name and of the key of its issuer (RFC 6960, 4.1.1)
        var certificateId = pki.LastOcspCertificateId!.Value;
        Assert.Equal("1.3.14.3.2.26", certificateId.HashAlgorithm);
        Assert.Equal(Sha1(pki.Intermediate.SubjectName.RawData), certificateId.IssuerNameHash);
        var publicKeyInfo = new AsnReader(pki.Intermediate.PublicKey.ExportSubjectPublicKeyInfo(), AsnEncodingRules.DER).ReadSequence();
        publicKeyInfo.ReadEncodedValue();
        Assert.Equal(Sha1(publicKeyInfo.ReadBitString(out _)), certificateId.IssuerKeyHash);
        Assert.Equal(pki.Signer.SerialNumberBytes.ToArray(), certificateId.SerialNumber);

        var data = PdfSignatureVerifier.GetValidationData(withValidationData);
        Assert.Equal(
            new[] { pki.Root, pki.Signer, authority.Certificate, pki.Intermediate, pki.Responder }.Select(certificate => certificate.Thumbprint).Order(StringComparer.Ordinal),
            data.Certificates.Select(certificate => certificate.Thumbprint).Order(StringComparer.Ordinal));
        Assert.Single(data.OcspResponses);
        Assert.Equal([pki.RootCrl], data.CertificateRevocationLists);

        // The VRI entry of the signature: the SHA-1 digest of its /Contents, in uppercase hexadecimal (ISO 32000-2, 12.8.4.4)
        var document = PdfDocument.Open(withValidationData);
        var store = document.Catalog.Get<PdfDictionary>(PdfName.Create("DSS"))!;
        var signatureContents = GetSignatureDictionary(document).Get<PdfString>(PdfNames.Contents)!;
        var vri = store.Get<PdfDictionary>(PdfName.Create("VRI"))!;
        var entry = vri.Get<PdfDictionary>(PdfName.Create(Convert.ToHexString(Sha1(signatureContents.Span))))!;
        Assert.HasCount(5, entry.Get<PdfArray>(PdfName.Create("Cert"))!);
        Assert.Equal(store.Get<PdfArray>(PdfName.Create("OCSPs"))![0], entry.Get<PdfArray>(PdfName.Create("OCSP"))![0]);
        Assert.Equal(store.Get<PdfArray>(PdfName.Create("CRLs"))![0], entry.Get<PdfArray>(PdfName.Create("CRL"))![0]);

        // The chain of the signer is built offline from the store
        using (var chain = new X509Chain())
        {
            chain.ChainPolicy.TrustMode = X509ChainTrustMode.CustomRootTrust;
            chain.ChainPolicy.CustomTrustStore.Add(trustedRoot);
            chain.ChainPolicy.ExtraStore.AddRange(data.Certificates);
            chain.ChainPolicy.RevocationMode = X509RevocationMode.NoCheck;
            chain.ChainPolicy.DisableCertificateDownloads = true;
            Assert.True(chain.Build(PdfSignatureVerifier.Verify(withValidationData).Single().Certificate!));
        }

        // PAdES B-LTA, then the validation data of the document time stamp: the data the store has is not downloaded again
        var timestamped = await PdfSigner.TimestampAsync(PdfDocument.Open(withValidationData), new PdfTimestampOptions(new Uri("http://timestamp.example.com/")) { HttpClient = timestampClient }, XunitCancellationToken);
        using var secondClient = new HttpClient(pki, disposeHandler: false);
        var secondOptions = new PdfValidationDataOptions { DownloadMissingData = true, HttpClient = secondClient, IncludeVri = true };
        var extended = await PdfSigner.AddValidationDataAsync(PdfDocument.Open(timestamped), secondOptions, XunitCancellationToken);
        Assert.HasCount(3, pki.Requests);
        Assert.HasCount(2, PdfDocument.Open(extended).Catalog.Get<PdfDictionary>(PdfName.Create("DSS"))!.Get<PdfDictionary>(PdfName.Create("VRI"))!);
        Assert.Single(PdfSignatureVerifier.GetValidationData(extended).OcspResponses);

        var signatures = PdfSignatureVerifier.Verify(extended);
        Assert.HasCount(2, signatures);
        Assert.All(signatures, signature => Assert.True(signature.IsValid, signature.Error));
        Assert.True(signatures[0].AreModificationsPermitted);
        Assert.Equal([PdfModificationKind.ValidationData, PdfModificationKind.DocumentTimestamp], signatures[0].Modifications.Select(modification => modification.Kind).Distinct().Order());
    }

    [Fact]
    public async Task RevocationListsAreDownloadedWhenTheResponderFails()
    {
        using var pki = new TestCertificateAuthority { FailOcsp = true };
        using var httpClient = new HttpClient(pki, disposeHandler: false);
        var signedFile = PdfSigner.Sign(CreateDocument(), new PdfSignatureOptions(pki.Signer));
        var options = new PdfValidationDataOptions { DownloadMissingData = true, HttpClient = httpClient };
        options.Certificates.Add(pki.Root);

        var withValidationData = await PdfSigner.AddValidationDataAsync(PdfDocument.Open(signedFile), options, XunitCancellationToken);

        var data = PdfSignatureVerifier.GetValidationData(withValidationData);
        Assert.Empty(data.OcspResponses);
        Assert.Equal([pki.IntermediateCrl, pki.RootCrl], data.CertificateRevocationLists);
        Assert.Null(PdfDocument.Open(withValidationData).Catalog.Get<PdfDictionary>(PdfName.Create("DSS"))!.Get<PdfDictionary>(PdfName.Create("VRI")));

        pki.FailCrls = true;
        var exception = await Assert.ThrowsAsync<HttpRequestException>(() => PdfSigner.AddValidationDataAsync(PdfDocument.Open(signedFile), options, XunitCancellationToken));
        Assert.Contains("Test signer", exception.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(TestHttpFailure.NoResponse)]
    [InlineData(TestHttpFailure.ContentNeverEnds)]
    [InlineData(TestHttpFailure.ContentIsCut)]
    [InlineData(TestHttpFailure.ContentIsEndless)]
    [InlineData(TestHttpFailure.ContentIsAnnouncedTooLarge)]
    public async Task TheNextAddressOfTheValidationDataIsTriedAfterAFailure(TestHttpFailure failure)
    {
        using var pki = new TestCertificateAuthority();
        using var handler = new TestUnreliableHandler(pki);
        handler.Failures.Add(TestCertificateAuthority.OcspUri.AbsolutePath, failure);
        using var httpClient = new HttpClient(handler, disposeHandler: false) { Timeout = TimeSpan.FromSeconds(1) };
        var signedFile = PdfSigner.Sign(CreateDocument(), new PdfSignatureOptions(pki.Signer));
        var options = new PdfValidationDataOptions { DownloadMissingData = true, HttpClient = httpClient };
        options.Certificates.Add(pki.Root);

        var withValidationData = await PdfSigner.AddValidationDataAsync(PdfDocument.Open(signedFile), options, XunitCancellationToken);

        var data = PdfSignatureVerifier.GetValidationData(withValidationData);
        Assert.Empty(data.OcspResponses);
        Assert.Equal([pki.IntermediateCrl, pki.RootCrl], data.CertificateRevocationLists);
        Assert.True(handler.BytesRead <= 2 * 1024 * 1024);

        // No other address: the documented exception. The issuer that is not found leaves the chain incomplete
        handler.Failures.Add(TestCertificateAuthority.IntermediateCrlUri.AbsolutePath, failure);
        handler.Failures.Add(TestCertificateAuthority.IntermediateUri.AbsolutePath, failure);
        options = new PdfValidationDataOptions { DownloadMissingData = true, HttpClient = httpClient, MaxCertificateRevocationListSize = 100_000 };
        var exception = await Assert.ThrowsAsync<HttpRequestException>(() => PdfSigner.AddValidationDataAsync(PdfDocument.Open(signedFile), options, XunitCancellationToken));
        Assert.Contains("Test signer", exception.Message, StringComparison.Ordinal);
        Assert.IsType<HttpRequestException>(exception.InnerException);
    }

    [Theory]
    [InlineData(TestHttpFailure.NoResponse)]
    [InlineData(TestHttpFailure.ContentNeverEnds)]
    public async Task TheDownloadOfTheValidationDataIsCanceled(TestHttpFailure failure)
    {
        using var pki = new TestCertificateAuthority();
        using var handler = new TestUnreliableHandler(pki);
        handler.Failures.Add(TestCertificateAuthority.OcspUri.AbsolutePath, failure);
        using var httpClient = new HttpClient(handler, disposeHandler: false) { Timeout = Timeout.InfiniteTimeSpan };
        var signedFile = PdfSigner.Sign(CreateDocument(), new PdfSignatureOptions(pki.Signer));
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(XunitCancellationToken);

        var task = PdfSigner.AddValidationDataAsync(PdfDocument.Open(signedFile), new PdfValidationDataOptions { DownloadMissingData = true, HttpClient = httpClient }, cancellation.Token);
        await handler.Waiting.Task.WaitAsync(XunitCancellationToken);
        await cancellation.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => task);
        Assert.DoesNotContain("GET " + TestCertificateAuthority.IntermediateCrlUri, handler.Requests);
    }

    [Fact]
    public async Task TheDownloadsOfTheValidationDataAreLimited()
    {
        using var pki = new TestCertificateAuthority();
        using var handler = new TestUnreliableHandler(pki);
        using var httpClient = new HttpClient(handler, disposeHandler: false);

        // The author of the document chooses the addresses of the certificates
        var addresses = Enumerable.Range(0, 50).Select(index => string.Create(CultureInfo.InvariantCulture, $"http://pki.example.com/unknown{index}")).ToArray();
        using var signer = pki.CreateSigner("CN=Many addresses", 9, addresses, addresses);
        var signedFile = PdfSigner.Sign(CreateDocument(), new PdfSignatureOptions(signer));
        await Assert.ThrowsAsync<HttpRequestException>(() => PdfSigner.AddValidationDataAsync(PdfDocument.Open(signedFile), new PdfValidationDataOptions { DownloadMissingData = true, HttpClient = httpClient }, XunitCancellationToken));
        Assert.Equal(10, handler.Requests.Count(request => request.StartsWith("POST ", StringComparison.Ordinal)));
        Assert.Equal(10, handler.Requests.Count(request => request.StartsWith("GET http://pki.example.com/unknown", StringComparison.Ordinal)));

        // A revocation list over the limit is a failure of its address, and is not read whole
        pki.FailOcsp = true;
        handler.Failures.Add(TestCertificateAuthority.IntermediateCrlUri.AbsolutePath, TestHttpFailure.ContentIsEndless);
        signedFile = PdfSigner.Sign(CreateDocument(), new PdfSignatureOptions(pki.Signer));
        var exception = await Assert.ThrowsAsync<HttpRequestException>(() => PdfSigner.AddValidationDataAsync(PdfDocument.Open(signedFile), new PdfValidationDataOptions { DownloadMissingData = true, HttpClient = httpClient, MaxCertificateRevocationListSize = 1_000_000 }, XunitCancellationToken));
        Assert.Equal(HttpRequestError.ConfigurationLimitExceeded, Assert.IsType<HttpRequestException>(exception.InnerException).HttpRequestError);
        Assert.InRange(handler.BytesRead, 1_000_000, 2_000_000);

        Assert.Throws<ArgumentOutOfRangeException>(() => new PdfValidationDataOptions { MaxCertificateRevocationListSize = 0 });
    }

    [Theory]
    [InlineData("ocsp")]
    [InlineData("crl")]
    public async Task RevocationEvidenceThatDoesNotCoverTheTimeOfTheSignatureIsDownloadedAgain(string evidence)
    {
        // Alice signed yesterday, and the evidence of that time is valid for an hour
        using var pki = new TestCertificateAuthority();
        var aliceTime = DateTimeOffset.UtcNow.AddHours(-12);
        using var aliceAuthority = new TestTimestampAuthority(aliceTime);
        using var aliceTimestampClient = new HttpClient(aliceAuthority);
        using var pkiClient = new HttpClient(pki, disposeHandler: false);
        var timestampUri = new Uri("http://timestamp.example.com/");
        pki.FailOcsp = evidence == "crl";
        pki.OcspTime = aliceTime.AddMinutes(-1);
        pki.OcspValidity = TimeSpan.FromHours(1);
        var oldCrl = pki.CreateIntermediateCrl(aliceTime.AddMinutes(-1), aliceTime.AddHours(1));
        pki.IntermediateCrl = oldCrl;
        var validationOptions = new PdfValidationDataOptions { DownloadMissingData = true, HttpClient = pkiClient };
        validationOptions.Certificates.Add(pki.Root);
        var alice = await PdfSigner.SignAsync(CreateDocument(), new PdfSignatureOptions(pki.Signer) { TimestampAuthority = timestampUri, HttpClient = aliceTimestampClient }, XunitCancellationToken);
        var aliceFile = await PdfSigner.AddValidationDataAsync(PdfDocument.Open(alice), validationOptions, XunitCancellationToken);

        // The evidence covers the time of the time stamp of Alice: it is not downloaded again
        pki.Requests.Clear();
        await PdfSigner.AddValidationDataAsync(PdfDocument.Open(aliceFile), validationOptions, XunitCancellationToken);
        Assert.Empty(pki.Requests);

        // Bob, whose certificate has the same issuer and was revoked since, signs now; so does Alice again
        using var bob = pki.CreateSigner("CN=Bob", 5, [TestCertificateAuthority.OcspUri.AbsoluteUri], [TestCertificateAuthority.IntermediateCrlUri.AbsoluteUri]);
        var second = evidence == "crl" ? bob : pki.Signer;
        pki.SignerRevoked = evidence == "ocsp";
        pki.OcspTime = null;
        var newCrl = pki.CreateIntermediateCrl(DateTimeOffset.UtcNow.AddMinutes(-1), DateTimeOffset.UtcNow.AddDays(1), bob);
        pki.IntermediateCrl = newCrl;
        var both = PdfSigner.Sign(PdfDocument.Open(aliceFile), new PdfSignatureOptions(second));
        var file = await PdfSigner.AddValidationDataAsync(PdfDocument.Open(both), validationOptions, XunitCancellationToken);

        Assert.Equal(evidence == "crl" ? ["POST " + TestCertificateAuthority.OcspUri, "GET " + TestCertificateAuthority.IntermediateCrlUri] : ["POST " + TestCertificateAuthority.OcspUri], pki.Requests);
        var data = PdfSignatureVerifier.GetValidationData(file);
        Assert.HasCount(evidence == "crl" ? 0 : 2, data.OcspResponses);
        Assert.Equal(evidence == "crl" ? [oldCrl, pki.RootCrl, newCrl] : [pki.RootCrl], data.CertificateRevocationLists);
        var verificationOptions = new PdfSignatureVerificationOptions();
        verificationOptions.TrustedRoots.Add(pki.Root);
        var signature = PdfSignatureVerifier.Verify(file, options: null, verificationOptions)[1];
        Assert.True(signature.IsValid, signature.Error);
        Assert.Equal(PdfRevocationStatus.Revoked, signature.RevocationStatus);
        Assert.False(signature.IsTrusted);

        // The new evidence is kept: nothing is downloaded again
        pki.Requests.Clear();
        await PdfSigner.AddValidationDataAsync(PdfDocument.Open(file), validationOptions, XunitCancellationToken);
        Assert.Empty(pki.Requests);

        // Old evidence is not enough when the new one cannot be downloaded
        pki.FailOcsp = true;
        pki.FailCrls = true;
        await Assert.ThrowsAsync<HttpRequestException>(() => PdfSigner.AddValidationDataAsync(PdfDocument.Open(both), validationOptions, XunitCancellationToken));
    }

    [Fact]
    public void ValidationDataIsAssociatedWithTheSignaturesWithoutDownload()
    {
        using var pki = new TestCertificateAuthority();
        var options = new PdfSignatureOptions(pki.Signer);
        options.Certificates.Add(pki.Intermediate);
        var signedFile = PdfSigner.Sign(CreateDocument(), options);

        var validationOptions = new PdfValidationDataOptions { IncludeVri = true };
        validationOptions.Certificates.Add(pki.Root);
        validationOptions.CertificateRevocationLists.Add(pki.IntermediateCrl);
        validationOptions.CertificateRevocationLists.Add(pki.RootCrl);
        validationOptions.CertificateRevocationLists.Add(CertificateRevocationList);
        var withValidationData = PdfSigner.AddValidationData(PdfDocument.Open(signedFile), validationOptions);

        Assert.Empty(pki.Requests);
        var document = PdfDocument.Open(withValidationData);
        var store = document.Catalog.Get<PdfDictionary>(PdfName.Create("DSS"))!;
        Assert.HasCount(3, store.Get<PdfArray>(PdfName.Create("CRLs"))!);
        var entry = (PdfDictionary)store.Get<PdfDictionary>(PdfName.Create("VRI"))!.Single().Value;
        Assert.HasCount(3, entry.Get<PdfArray>(PdfName.Create("Cert"))!);

        // The revocation lists of the issuers of the chain only, and no OCSP response
        var crls = entry.Get<PdfArray>(PdfName.Create("CRL"))!.Select(item => ((PdfStream)PdfReference.ResolveIfReference(item)!).GetDecodedData()).ToList();
        Assert.Equal([pki.IntermediateCrl, pki.RootCrl], crls);
        Assert.Null(entry.Get<PdfArray>(PdfName.Create("OCSP")));

        // The streams the store has are referenced, not added again
        var again = PdfSigner.AddValidationData(document, validationOptions);
        var againStore = PdfDocument.Open(again).Catalog.Get<PdfDictionary>(PdfName.Create("DSS"))!;
        Assert.HasCount(3, againStore.Get<PdfArray>(PdfName.Create("CRLs"))!);
        var againEntry = (PdfDictionary)againStore.Get<PdfDictionary>(PdfName.Create("VRI"))!.Single().Value;
        Assert.Equal(entry.Get<PdfArray>(PdfName.Create("CRL"))!.Cast<PdfReference>().Select(item => item.ObjectNumber), againEntry.Get<PdfArray>(PdfName.Create("CRL"))!.Cast<PdfReference>().Select(item => item.ObjectNumber));

        Assert.Throws<ArgumentException>(() => PdfSigner.AddValidationData(PdfDocument.Open(signedFile), new PdfValidationDataOptions { DownloadMissingData = true }));
    }

    [Fact]
    public async Task Example_ExternalSigner()
    {
        using var key = RSA.Create(2048);
        var now = DateTimeOffset.UtcNow;
        using var certificateWithKey = new CertificateRequest("CN=Remote signer", key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1).CreateSelfSigned(now.AddDays(-1), now.AddYears(1));
        using var certificate = X509CertificateLoader.LoadCertificate(certificateWithKey.RawData);
        var document = CreateDocument();

        #region PdfSigning_ExternalSigner
        // The private key stays in a key management service: the library gives the digest to sign, the service returns the signature value
        var externalSigner = PdfExternalSigner.Create((request, cancellationToken) =>
        {
            // Such as the Sign operation of a cloud key management service, with request.Hash and request.SignatureAlgorithm
            var signatureValue = key.SignHash(request.Hash.ToArray(), request.HashAlgorithm, request.RsaSignaturePadding!);
            return ValueTask.FromResult(signatureValue);
        });

        // The certificate has no private key
        var options = new PdfSignatureOptions(certificate, externalSigner) { Reason = "I approve this contract" };
        var signed = await PdfSigner.SignAsync(document, options, XunitCancellationToken);
        #endregion

        Assert.False(certificate.HasPrivateKey);
        var signature = PdfSignatureVerifier.Verify(signed).Single();
        Assert.True(signature.IsValid, signature.Error);
        Assert.Equal(certificate.Thumbprint, signature.Certificate!.Thumbprint);
        Assert.Equal(PdfSignatureLevel.BaselineB, signature.Level);
    }

    [Theory]
    [InlineData("rsa", "SHA256")]
    [InlineData("rsa-pss", "SHA384")]
    [InlineData("ecdsa-p1363", "SHA256")]
    [InlineData("ecdsa-der", "SHA512")]
    public async Task ExternalSignersSignWithRsaRsaPssAndEcdsa(string kind, string hashAlgorithm)
    {
        using var certificateWithKey = CreateCertificate(kind.StartsWith("ecdsa", StringComparison.Ordinal) ? "ecdsa" : "rsa");
        using var certificate = X509CertificateLoader.LoadCertificate(certificateWithKey.RawData);
        PdfSignatureRequest? received = null;
        var externalSigner = PdfExternalSigner.Create((request, _) =>
        {
            received = request;
            if (kind.StartsWith("ecdsa", StringComparison.Ordinal))
            {
                using var ecdsa = certificateWithKey.GetECDsaPrivateKey()!;
                var format = kind == "ecdsa-der" ? DSASignatureFormat.Rfc3279DerSequence : DSASignatureFormat.IeeeP1363FixedFieldConcatenation;
                return ValueTask.FromResult(ecdsa.SignHash(request.Hash.Span, format));
            }

            using var rsa = certificateWithKey.GetRSAPrivateKey()!;
            return ValueTask.FromResult(rsa.SignHash(request.Hash.ToArray(), request.HashAlgorithm, request.RsaSignaturePadding!));
        });
        var options = new PdfSignatureOptions(certificate, externalSigner)
        {
            HashAlgorithm = new HashAlgorithmName(hashAlgorithm),
            RsaSignaturePadding = kind == "rsa-pss" ? RSASignaturePadding.Pss : null,
        };

        var signed = await PdfSigner.SignAsync(CreateDocument(), options, XunitCancellationToken);

        var expectedAlgorithm = kind switch
        {
            "rsa" => PdfSignatureAlgorithm.RsaPkcs1,
            "rsa-pss" => PdfSignatureAlgorithm.RsaPss,
            _ => PdfSignatureAlgorithm.Ecdsa,
        };
        Assert.NotNull(received);
        Assert.Equal(expectedAlgorithm, received.SignatureAlgorithm);
        Assert.Equal(new HashAlgorithmName(hashAlgorithm), received.HashAlgorithm);
        Assert.Equal(CryptographicOperations.HashData(received.HashAlgorithm, received.Data.Span), received.Hash.ToArray());

        var signature = PdfSignatureVerifier.Verify(signed).Single();
        Assert.True(signature.IsValid, signature.Error);

        // The signature is checked by SignedCms too: an ECDSA signature value is DER encoded in CMS
        var cms = DecodeWithContent(signed, signature);
        cms.CheckSignature(verifySignatureOnly: true);
        if (expectedAlgorithm == PdfSignatureAlgorithm.Ecdsa)
        {
            Assert.Equal(0x30, cms.SignerInfos[0].GetSignature()[0]);
        }
    }

    [Fact]
    public async Task TheSignatureValueOfAnExternalSignerIsChecked()
    {
        using var certificate = CreateCertificate("rsa");
        using var other = CreateCertificate("rsa");
        using var publicOnly = X509CertificateLoader.LoadCertificate(certificate.RawData);
        var wrongKey = PdfExternalSigner.Create((request, _) =>
        {
            using var rsa = other.GetRSAPrivateKey()!;
            return ValueTask.FromResult(rsa.SignHash(request.Hash.ToArray(), request.HashAlgorithm, RSASignaturePadding.Pkcs1));
        });
        await Assert.ThrowsAsync<CryptographicException>(() => PdfSigner.SignAsync(CreateDocument(), new PdfSignatureOptions(publicOnly, wrongKey), XunitCancellationToken));

        var wrongPadding = PdfExternalSigner.Create((request, _) =>
        {
            using var rsa = certificate.GetRSAPrivateKey()!;
            return ValueTask.FromResult(rsa.SignHash(request.Hash.ToArray(), request.HashAlgorithm, RSASignaturePadding.Pss));
        });
        await Assert.ThrowsAsync<CryptographicException>(() => PdfSigner.SignAsync(CreateDocument(), new PdfSignatureOptions(publicOnly, wrongPadding), XunitCancellationToken));
    }

    [Fact]
    public async Task Example_CscSigner()
    {
        using var service = new TestCscService();
        using var httpClient = new HttpClient(service);
        var document = CreateDocument();

        #region PdfSigning_Csc
        // The authorization factors the user entered, such as a PIN and a one-time password
        var factors = new Dictionary<string, string>(StringComparer.Ordinal) { ["PIN"] = "123456", ["OTP"] = "424242" };

        // A credential of a remote signing service (Cloud Signature Consortium API v2): the service holds the key
        var authorization = new PdfCscAuthorization
        {
            AccessToken = "access-token", // the OAuth 2.0 access token the application got from the service
            AuthorizationDataProvider = (request, cancellationToken) =>
            {
                // The credential asks for the authorization factors its objects describe
                IReadOnlyDictionary<string, string> values = request.Objects.ToDictionary(item => item.Id, item => factors[item.Id], StringComparer.Ordinal);
                return ValueTask.FromResult(values);
            },
        };
        var signer = await PdfCscSigner.CreateAsync(httpClient, new Uri("https://signing.example.com/csc/v2/"), "credential-1", authorization, XunitCancellationToken);

        var options = new PdfSignatureOptions(signer.Certificate, signer) { Reason = "I approve this contract" };
        options.Certificates.AddRange(signer.Chain);
        var signed = await PdfSigner.SignAsync(document, options, XunitCancellationToken);
        #endregion

        var signature = PdfSignatureVerifier.Verify(signed).Single();
        Assert.True(signature.IsValid, signature.Error);
        Assert.Equal(service.Certificate.Thumbprint, signature.Certificate!.Thumbprint);
        Assert.Contains(service.Issuer.Thumbprint, signature.Certificates.Select(item => item.Thumbprint));
        Assert.Equal(["credentials/info", "credentials/authorize", "signatures/signHash"], service.Operations);
        Assert.Equal("explicit", signer.AuthorizationMode);
        Assert.Equal("PIN AND OTP", signer.AuthorizationExpression);
        Assert.Equal(["PIN", "OTP"], signer.AuthorizationObjects.Select(item => item.Id));
        Assert.Equal("chain", (string?)service.Requests["credentials/info"]["certificates"]);
        Assert.Equal("2.16.840.1.101.3.4.2.1", (string?)service.Requests["signatures/signHash"]["hashAlgorithmOID"]);
    }

    [Theory]
    [InlineData("rsa", "SHA256", null, "1.2.840.113549.1.1.1")]
    [InlineData("rsa", "SHA384", null, "1.2.840.113549.1.1.12")]
    [InlineData("rsa-pss", "SHA256", null, "1.2.840.113549.1.1.10")]
    [InlineData("ecdsa", "SHA256", null, "1.2.840.10045.2.1")]
    [InlineData("ecdsa", "SHA512", "1.2.840.10045.4.3.4", "1.2.840.10045.4.3.4")]
    public async Task CscSignersSignWithRsaRsaPssAndEcdsa(string kind, string hashAlgorithm, string? keyAlgorithm, string expectedSignatureAlgorithm)
    {
        using var service = new TestCscService(kind == "ecdsa" ? "ecdsa" : "rsa", authorizationMode: "implicit");
        if (keyAlgorithm is not null)
        {
            service.KeyAlgorithms = [keyAlgorithm];
        }
        else if (hashAlgorithm == "SHA384")
        {
            service.KeyAlgorithms = ["1.2.840.113549.1.1.12"];
        }

        using var httpClient = new HttpClient(service);
        var signer = await PdfCscSigner.CreateAsync(httpClient, new Uri("https://signing.example.com/csc/v2"), TestCscService.CredentialId, new PdfCscAuthorization { AccessTokenProvider = _ => ValueTask.FromResult(TestCscService.AccessToken) }, XunitCancellationToken);
        var options = new PdfSignatureOptions(signer.Certificate, signer)
        {
            HashAlgorithm = new HashAlgorithmName(hashAlgorithm),
            RsaSignaturePadding = kind == "rsa-pss" ? RSASignaturePadding.Pss : null,
        };

        var signed = await PdfSigner.SignAsync(CreateDocument(), options, XunitCancellationToken);

        var signature = PdfSignatureVerifier.Verify(signed).Single();
        Assert.True(signature.IsValid, signature.Error);
        var signHash = service.Requests["signatures/signHash"];
        Assert.Equal(expectedSignatureAlgorithm, (string?)signHash["signAlgo"]);
        Assert.Equal(kind == "rsa-pss", signHash["signAlgoParams"] is not null);

        // An implicit authorization asks for the activation data without factors of the user
        Assert.Null(service.Requests["credentials/authorize"]["authData"]);
    }

    [Fact]
    public async Task ACscCredentialAuthorizedWithOAuthOrActivationDataIsNotAuthorizedAgain()
    {
        using var oauth = new TestCscService(authorizationMode: "oauth2code");
        using var oauthClient = new HttpClient(oauth);
        var signer = await PdfCscSigner.CreateAsync(oauthClient, new Uri("https://signing.example.com/csc/v2/"), TestCscService.CredentialId, new PdfCscAuthorization { AccessToken = TestCscService.AccessToken }, XunitCancellationToken);
        var signed = await PdfSigner.SignAsync(CreateDocument(), new PdfSignatureOptions(signer.Certificate, signer), XunitCancellationToken);
        Assert.True(PdfSignatureVerifier.Verify(signed).Single().IsValid);
        Assert.Equal(["credentials/info", "signatures/signHash"], oauth.Operations);

        using var explicitService = new TestCscService();
        using var explicitClient = new HttpClient(explicitService);
        PdfCscAuthorizationRequest? received = null;
        var authorization = new PdfCscAuthorization
        {
            AccessToken = TestCscService.AccessToken,
            SignatureActivationDataProvider = (request, _) =>
            {
                received = request;
                return ValueTask.FromResult("sad-1");
            },
        };
        signer = await PdfCscSigner.CreateAsync(explicitClient, new Uri("https://signing.example.com/csc/v2/"), TestCscService.CredentialId, authorization, XunitCancellationToken);
        signed = await PdfSigner.SignAsync(CreateDocument(), new PdfSignatureOptions(signer.Certificate, signer), XunitCancellationToken);
        Assert.True(PdfSignatureVerifier.Verify(signed).Single().IsValid);
        Assert.Equal(["credentials/info", "signatures/signHash"], explicitService.Operations);
        Assert.NotNull(received);
        Assert.Equal(TestCscService.CredentialId, received.CredentialId);
        Assert.Equal(32, received.Hash.Length);
        Assert.Equal(HashAlgorithmName.SHA256, received.HashAlgorithm);
    }

    [Fact]
    public async Task TheErrorsOfACscServiceAreReported()
    {
        using var service = new TestCscService();
        using var httpClient = new HttpClient(service);
        var serviceUri = new Uri("https://signing.example.com/csc/v2/");

        // A wrong access token
        var unauthorized = await Assert.ThrowsAsync<HttpRequestException>(() => PdfCscSigner.CreateAsync(httpClient, serviceUri, TestCscService.CredentialId, new PdfCscAuthorization { AccessToken = "wrong" }, XunitCancellationToken));
        Assert.Equal(HttpStatusCode.Unauthorized, unauthorized.StatusCode);
        Assert.Contains("invalid_token", unauthorized.Message, StringComparison.Ordinal);

        // An explicit credential without the factors of the user
        var signer = await PdfCscSigner.CreateAsync(httpClient, serviceUri, TestCscService.CredentialId, new PdfCscAuthorization { AccessToken = TestCscService.AccessToken }, XunitCancellationToken);
        await Assert.ThrowsAsync<InvalidOperationException>(() => PdfSigner.SignAsync(CreateDocument(), new PdfSignatureOptions(signer.Certificate, signer), XunitCancellationToken));

        // A wrong PIN
        var wrongPin = new PdfCscAuthorization
        {
            AccessToken = TestCscService.AccessToken,
            AuthorizationDataProvider = (_, _) => ValueTask.FromResult<IReadOnlyDictionary<string, string>>(new Dictionary<string, string>(StringComparer.Ordinal) { ["PIN"] = "000000", ["OTP"] = TestCscService.Otp }),
        };
        signer = await PdfCscSigner.CreateAsync(httpClient, serviceUri, TestCscService.CredentialId, wrongPin, XunitCancellationToken);
        var exception = await Assert.ThrowsAsync<HttpRequestException>(() => PdfSigner.SignAsync(CreateDocument(), new PdfSignatureOptions(signer.Certificate, signer), XunitCancellationToken));
        Assert.Equal(HttpStatusCode.BadRequest, exception.StatusCode);
        Assert.Contains("Invalid PIN or OTP", exception.Message, StringComparison.Ordinal);

        // A signature value of another hash is rejected before it is embedded
        var authorization = new PdfCscAuthorization
        {
            AccessToken = TestCscService.AccessToken,
            AuthorizationDataProvider = (_, _) => ValueTask.FromResult<IReadOnlyDictionary<string, string>>(new Dictionary<string, string>(StringComparer.Ordinal) { ["PIN"] = TestCscService.Pin, ["OTP"] = TestCscService.Otp }),
        };
        signer = await PdfCscSigner.CreateAsync(httpClient, serviceUri, TestCscService.CredentialId, authorization, XunitCancellationToken);
        service.SignsAnotherHash = true;
        await Assert.ThrowsAsync<CryptographicException>(() => PdfSigner.SignAsync(CreateDocument(), new PdfSignatureOptions(signer.Certificate, signer), XunitCancellationToken));

        // An HTTP error of signHash
        service.SignsAnotherHash = false;
        service.FailingOperation = "signatures/signHash";
        exception = await Assert.ThrowsAsync<HttpRequestException>(() => PdfSigner.SignAsync(CreateDocument(), new PdfSignatureOptions(signer.Certificate, signer), XunitCancellationToken));
        Assert.Contains("invalid_request: The service failed", exception.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("credentials/info", TestHttpFailure.NoResponse)]
    [InlineData("credentials/info", TestHttpFailure.ContentNeverEnds)]
    [InlineData("credentials/info", TestHttpFailure.ContentIsCut)]
    [InlineData("credentials/info", TestHttpFailure.ContentIsEndless)]
    [InlineData("credentials/authorize", TestHttpFailure.ContentIsCut)]
    [InlineData("signatures/signHash", TestHttpFailure.NoResponse)]
    [InlineData("signatures/signHash", TestHttpFailure.ContentNeverEnds)]
    [InlineData("signatures/signHash", TestHttpFailure.ContentIsCut)]
    [InlineData("signatures/signHash", TestHttpFailure.ContentIsEndless)]
    [InlineData("signatures/signHash", TestHttpFailure.ContentIsAnnouncedTooLarge)]
    public async Task ACscServiceThatDoesNotAnswerIsReported(string operation, TestHttpFailure failure)
    {
        using var service = new TestCscService();
        using var handler = new TestUnreliableHandler(service);
        handler.Failures.Add("/csc/v2/" + operation, failure);
        using var httpClient = new HttpClient(handler, disposeHandler: false) { Timeout = TimeSpan.FromSeconds(1) };
        var authorization = new PdfCscAuthorization
        {
            AccessToken = TestCscService.AccessToken,
            AuthorizationDataProvider = (_, _) => ValueTask.FromResult<IReadOnlyDictionary<string, string>>(new Dictionary<string, string>(StringComparer.Ordinal) { ["PIN"] = TestCscService.Pin, ["OTP"] = TestCscService.Otp }),
        };

        if (failure is TestHttpFailure.ContentIsEndless or TestHttpFailure.ContentIsAnnouncedTooLarge)
        {
            await Assert.ThrowsAsync<InvalidDataException>(SignAsync);
            Assert.True(handler.BytesRead <= 2 * 1024 * 1024);
        }
        else
        {
            var exception = await Assert.ThrowsAsync<HttpRequestException>(SignAsync);
            Assert.Equal(failure is not TestHttpFailure.ContentIsCut, exception.InnerException is TimeoutException);
        }

        async Task SignAsync()
        {
            var signer = await PdfCscSigner.CreateAsync(httpClient, new Uri("https://signing.example.com/csc/v2/"), TestCscService.CredentialId, authorization, XunitCancellationToken);
            await PdfSigner.SignAsync(CreateDocument(), new PdfSignatureOptions(signer.Certificate, signer), XunitCancellationToken);
        }
    }

    [Fact]
    public async Task ACscSignatureIsCanceled()
    {
        using var service = new TestCscService();
        using var handler = new TestUnreliableHandler(service);
        handler.Failures.Add("/csc/v2/credentials/info", TestHttpFailure.ContentNeverEnds);
        using var httpClient = new HttpClient(handler, disposeHandler: false) { Timeout = Timeout.InfiniteTimeSpan };
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(XunitCancellationToken);

        var task = PdfCscSigner.CreateAsync(httpClient, new Uri("https://signing.example.com/csc/v2/"), TestCscService.CredentialId, new PdfCscAuthorization { AccessToken = TestCscService.AccessToken }, cancellation.Token);
        await handler.Waiting.Task.WaitAsync(XunitCancellationToken);
        await cancellation.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => task);
    }

    [Theory]
    [InlineData("null-object")]
    [InlineData("null-algorithm")]
    [InlineData("invalid-base64-certificate")]
    [InlineData("invalid-certificate")]
    public async Task InvalidCredentialInformationIsRejected(string kind)
    {
        using var service = new TestCscService
        {
            CredentialInfoTransform = info =>
            {
                switch (kind)
                {
                    case "null-object":
                        info["auth"]!["objects"]!.AsArray().Add(null);
                        break;
                    case "null-algorithm":
                        info["key"]!["algo"]!.AsArray().Add(null);
                        break;
                    case "invalid-base64-certificate":
                        info["cert"]!["certificates"]!.AsArray().Add("not base64!");
                        break;
                    default:
                        info["cert"]!["certificates"]!.AsArray().Add("AAAA");
                        break;
                }
            },
        };
        using var httpClient = new HttpClient(service);
        var authorization = new PdfCscAuthorization { AccessToken = TestCscService.AccessToken };
        await Assert.ThrowsAsync<InvalidDataException>(() => PdfCscSigner.CreateAsync(httpClient, new Uri("https://signing.example.com/csc/v2/"), TestCscService.CredentialId, authorization, XunitCancellationToken));
    }

    [Theory]
    [InlineData("""{"signatures":[]}""")]
    [InlineData("""{"signatures":["not base64!"]}""")]
    [InlineData("""{"signatures":null}""")]
    [InlineData("""[1, 2]""")]
    [InlineData("""{""")]
    public void InvalidCscResponsesAreRejected(string json)
    {
        Assert.Throws<InvalidDataException>(() => CscProtocol.ReadSignHash(Encoding.UTF8.GetBytes(json)));
        Assert.Throws<InvalidDataException>(() => CscProtocol.ReadCredentialInfo(Encoding.UTF8.GetBytes(json)));
    }

    [Fact]
    public void Example_RemoveSignatures()
    {
        using var certificate = CreateCertificate("rsa");
        var signedFile = PdfSigner.Sign(CreateDocument(), new PdfSignatureOptions(certificate) { Certification = PdfCertificationLevel.FormFilling });

        #region PdfSigning_RemoveSignatures
        var document = PdfDocument.Open(signedFile);
        var result = document.RemoveSignatures();

        // A full save: an incremental save would keep the signed revision in the file
        var unsigned = document.ToByteArray();
        #endregion

        Assert.Equal(["Signature1"], result.ClearedFields);
        Assert.Empty(result.RemovedFields);
        Assert.True(result.RemovedCertification);
        Assert.NotEmpty(result.Warnings);
        Assert.Empty(PdfSignatureVerifier.Verify(unsigned));
        var reopened = PdfDocument.Open(unsigned);
        Assert.Null(reopened.Catalog[PdfName.Create("Perms")]);
        Assert.Equal(1, reopened.Form.Dictionary!.GetInteger(PdfName.Create("SigFlags"), 0));
        var field = Assert.IsType<PdfSignatureField>(Assert.Single(reopened.Form.GetFields()));
        Assert.False(field.IsSigned);
        Assert.Equal(-1, unsigned.AsSpan().IndexOf("/ByteRange"u8));

        // The field is signed again, and the document can be certified again
        var signedAgain = PdfSigner.Sign(reopened, new PdfSignatureOptions(certificate) { FieldName = "Signature1", Certification = PdfCertificationLevel.NoChanges });
        var signature = PdfSignatureVerifier.Verify(signedAgain).Single();
        Assert.True(signature.IsValid, signature.Error);
        Assert.Equal("Signature1", signature.FieldName);
        Assert.Equal(PdfCertificationLevel.NoChanges, signature.CertificationLevel);
    }

    [Fact]
    public async Task RemovingSignaturesRemovesTheDocumentTimestampsAndTheValidationData()
    {
        using var certificate = CreateCertificate("rsa");
        using var authority = new TestTimestampAuthority(new DateTimeOffset(2026, 1, 2, 3, 4, 5, TimeSpan.Zero));
        using var httpClient = new HttpClient(authority);
        var signedFile = PdfSigner.Sign(CreateDocument(), new PdfSignatureOptions(certificate));
        var validationData = new PdfValidationData();
        validationData.CertificateRevocationLists.Add(CertificateRevocationList);
        var withValidationData = PdfSigner.AddValidationData(PdfDocument.Open(signedFile), validationData);
        var timestamped = await PdfSigner.TimestampAsync(PdfDocument.Open(withValidationData), new PdfTimestampOptions(new Uri("http://timestamp.example.com/")) { HttpClient = httpClient }, XunitCancellationToken);
        Assert.HasCount(2, PdfSignatureVerifier.Verify(timestamped));

        // The document time stamps can be kept: the validation data stays with them
        var keep = PdfDocument.Open(timestamped);
        var kept = keep.RemoveSignatures(new PdfSignatureRemovalOptions { IncludeDocumentTimestamps = false });
        Assert.Equal(["Signature1"], kept.ClearedFields);
        Assert.False(kept.RemovedValidationData);
        Assert.NotNull(keep.Catalog[PdfName.Create("DSS")]);
        Assert.Equal(3, keep.Form.Dictionary!.GetInteger(PdfName.Create("SigFlags"), 0));

        var document = PdfDocument.Open(timestamped);
        var result = document.RemoveSignatures();
        Assert.Equal(["Signature1"], result.ClearedFields);
        Assert.Equal(["Signature2"], result.RemovedFields);
        Assert.True(result.RemovedValidationData);
        Assert.False(result.RemovedCertification);
        var unsigned = document.ToByteArray();
        Assert.Empty(PdfSignatureVerifier.Verify(unsigned));
        Assert.Empty(PdfSignatureVerifier.GetValidationData(unsigned).CertificateRevocationLists);
        var reopened = PdfDocument.Open(unsigned);
        Assert.Null(reopened.Catalog[PdfName.Create("DSS")]);
        Assert.Equal(["Signature1"], reopened.Form.GetFields().Select(field => field.FullName));
        Assert.Single(reopened.Pages[0].Annotations);
    }

    [Fact]
    public void RemovingSignaturesCanRemoveTheirFields()
    {
        using var certificate = CreateCertificate("ecdsa");
        var document = CreateDocument();
        document.Form.AddSignatureField(document.Pages[0], "Unsigned", new PdfRectangle(300, 100, 500, 150));
        var first = PdfSigner.Sign(document, new PdfSignatureOptions(certificate) { Appearance = new PdfSignatureAppearance(0, new PdfRectangle(50, 100, 250, 150)) });
        var second = PdfSigner.Sign(PdfDocument.Open(first), new PdfSignatureOptions(certificate));
        Assert.HasCount(2, PdfSignatureVerifier.Verify(second));

        var opened = PdfDocument.Open(second);
        var result = opened.RemoveSignatures(new PdfSignatureRemovalOptions { RemoveFields = true });

        Assert.Equal(["Signature1", "Signature2"], result.RemovedFields.Order(StringComparer.Ordinal));
        Assert.Empty(result.ClearedFields);
        var reopened = PdfDocument.Open(opened.ToByteArray());
        Assert.Equal(["Unsigned"], reopened.Form.GetFields().Select(field => field.FullName));
        Assert.Single(reopened.Pages[0].Annotations);
        Assert.Equal(1, reopened.Form.Dictionary!.GetInteger(PdfName.Create("SigFlags"), 0));

        // Without any signature field, the flags are removed
        reopened.Form.RemoveField(reopened.Form.FindField("Unsigned")!);
        Assert.Null(reopened.Form.Dictionary![PdfName.Create("SigFlags")]);
        Assert.Empty(reopened.Pages[0].Annotations);
    }

    [Fact]
    public void ClearingASignatureWritesAnEmptyAppearance()
    {
        using var certificate = CreateCertificate("rsa");
        var signed = PdfSigner.Sign(CreateDocument(), new PdfSignatureOptions(certificate) { Appearance = new PdfSignatureAppearance(0, new PdfRectangle(50, 100, 250, 150)) });
        var document = PdfDocument.Open(signed);
        var field = Assert.IsType<PdfSignatureField>(document.Form.FindField("Signature1"));
        var widget = field.Widgets.Single().Dictionary;
        var appearance = widget.Get<PdfDictionary>(PdfName.Create("AP"))!.Get<PdfStream>(PdfNames.N)!;
        Assert.NotEmpty(appearance.GetDecodedData());

        field.ClearSignature();

        Assert.False(field.IsSigned);
        var empty = widget.Get<PdfDictionary>(PdfName.Create("AP"))!.Get<PdfStream>(PdfNames.N)!;
        Assert.NotSame(appearance, empty);
        Assert.Empty(empty.GetDecodedData());
        Assert.Equal(1, document.Form.Dictionary!.GetInteger(PdfName.Create("SigFlags"), 0));

        // Clearing a field that is not signed changes nothing
        field.ClearSignature();
        Assert.Same(empty, widget.Get<PdfDictionary>(PdfName.Create("AP"))!.Get<PdfStream>(PdfNames.N));
    }

    [Fact]
    public void ClearingAnInheritedSignatureClearsTheFieldsThatInheritIt()
    {
        var document = CreateDocumentWithInheritedSignature();
        var first = Assert.IsType<PdfSignatureField>(document.Form.FindField("Parent.A"));
        var second = Assert.IsType<PdfSignatureField>(document.Form.FindField("Parent.B"));
        Assert.True(first.IsSigned);
        Assert.True(second.IsSigned);

        first.ClearSignature();

        Assert.False(first.IsSigned);
        Assert.False(second.IsSigned);
        Assert.Null(document.Form.Fields.Single().Dictionary[PdfName.Create("V")]);
        foreach (var field in new[] { first, second })
        {
            Assert.Empty(field.Widgets.Single().Dictionary.Get<PdfDictionary>(PdfName.Create("AP"))!.Get<PdfStream>(PdfNames.N)!.GetDecodedData());
        }

        Assert.Null(document.Catalog[PdfName.Create("Perms")]);
        Assert.Equal(1, document.Form.Dictionary!.GetInteger(PdfName.Create("SigFlags"), 0));
    }

    [Fact]
    public void RemovingANonTerminalSignedFieldRemovesItsCertification()
    {
        var document = CreateDocumentWithInheritedSignature();

        document.Form.RemoveField(document.Form.Fields.Single());

        Assert.Null(document.Catalog[PdfName.Create("Perms")]);
        Assert.Null(document.Form.Dictionary![PdfName.Create("SigFlags")]);
        Assert.Empty(document.Form.Fields);
        Assert.Empty(document.Pages[0].Annotations);
    }

    [Fact]
    public void RemovingAFieldThatInheritsASignatureKeepsTheSignatureOfItsParent()
    {
        var document = CreateDocumentWithInheritedSignature();

        document.Form.RemoveField(document.Form.FindField("Parent.A")!);

        Assert.NotNull(document.Catalog[PdfName.Create("Perms")]);
        Assert.True(Assert.IsType<PdfSignatureField>(document.Form.FindField("Parent.B")).IsSigned);
        Assert.Equal(3, document.Form.Dictionary!.GetInteger(PdfName.Create("SigFlags"), 0));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void RemovingSignaturesHandlesTheValuesOfWidgets(bool removeFields)
    {
        var document = new PdfDocument();
        var page = document.Pages.Add(new PdfSize(300, 200));
        var signature = document.Objects.Add(CreateSignatureDictionary());
        var parent = new PdfDictionary { [PdfName.Create("FT")] = PdfName.Create("Sig"), [PdfName.Create("T")] = PdfString.FromText("Signature") };
        var parentReference = document.Objects.Add(parent);
        var widget = CreateSignedWidget(document, page, parentReference, name: null);
        widget[PdfName.Create("FT")] = PdfName.Create("Sig");
        widget[PdfName.Create("V")] = signature;
        var widgetReference = document.Objects.Add(widget);
        parent[PdfNames.Kids] = new PdfArray(widgetReference);
        page.Dictionary[PdfNames.Annots] = new PdfArray(widgetReference);
        document.Catalog[PdfName.Create("AcroForm")] = new PdfDictionary { [PdfName.Create("Fields")] = new PdfArray(parentReference), [PdfName.Create("SigFlags")] = PdfInteger.Get(3) };

        var result = document.RemoveSignatures(new PdfSignatureRemovalOptions { RemoveFields = removeFields });

        if (removeFields)
        {
            Assert.Equal(["Signature"], result.RemovedFields);
            Assert.Empty(result.ClearedFields);
            Assert.Empty(document.Form.Fields);
            Assert.Empty(page.Annotations);
            Assert.Null(document.Form.Dictionary![PdfName.Create("SigFlags")]);
        }
        else
        {
            Assert.Equal(["Signature"], result.ClearedFields);
            Assert.False(widget.ContainsKey(PdfName.Create("V")));
            Assert.Empty(widget.Get<PdfDictionary>(PdfName.Create("AP"))!.Get<PdfStream>(PdfNames.N)!.GetDecodedData());
            Assert.Equal(1, document.Form.Dictionary!.GetInteger(PdfName.Create("SigFlags"), 0));
        }
    }

    [Fact]
    public void RemovingSignaturesClearsTheFieldsThatInheritASignature()
    {
        var document = CreateDocumentWithInheritedSignature();

        var result = document.RemoveSignatures();

        Assert.Equal(["Parent.A", "Parent.B"], result.ClearedFields.Order(StringComparer.Ordinal));
        Assert.True(result.RemovedCertification);
        foreach (var field in document.Form.GetFields())
        {
            Assert.False(Assert.IsType<PdfSignatureField>(field).IsSigned);
            Assert.Empty(field.Widgets.Single().Dictionary.Get<PdfDictionary>(PdfName.Create("AP"))!.Get<PdfStream>(PdfNames.N)!.GetDecodedData());
        }

        Assert.Equal(1, document.Form.Dictionary!.GetInteger(PdfName.Create("SigFlags"), 0));
    }

    // A signature field whose value is in a parent field, which two terminal fields inherit; the signature certifies the document
    private static PdfDocument CreateDocumentWithInheritedSignature()
    {
        var document = new PdfDocument();
        var page = document.Pages.Add(new PdfSize(300, 200));
        var signature = CreateSignatureDictionary();
        var signatureReference = document.Objects.Add(signature);
        var parent = new PdfDictionary
        {
            [PdfName.Create("FT")] = PdfName.Create("Sig"),
            [PdfName.Create("T")] = PdfString.FromText("Parent"),
            [PdfName.Create("V")] = signatureReference,
        };
        var parentReference = document.Objects.Add(parent);
        var first = document.Objects.Add(CreateSignedWidget(document, page, parentReference, "A"));
        var second = document.Objects.Add(CreateSignedWidget(document, page, parentReference, "B"));
        parent[PdfNames.Kids] = new PdfArray(first, second);
        page.Dictionary[PdfNames.Annots] = new PdfArray(first, second);
        document.Catalog[PdfName.Create("AcroForm")] = new PdfDictionary { [PdfName.Create("Fields")] = new PdfArray(parentReference), [PdfName.Create("SigFlags")] = PdfInteger.Get(3) };
        document.Catalog[PdfName.Create("Perms")] = new PdfDictionary { [PdfName.Create("DocMDP")] = signatureReference };
        return document;
    }

    private static PdfDictionary CreateSignatureDictionary() => new()
    {
        [PdfNames.Type] = PdfName.Create("Sig"),
        [PdfName.Create("Filter")] = PdfName.Create("Adobe.PPKLite"),
        [PdfName.Create("SubFilter")] = PdfName.Create("ETSI.CAdES.detached"),
        [PdfName.Create("Contents")] = PdfString.FromBytes([0], hexadecimal: true),
        [PdfName.Create("ByteRange")] = PdfArray.FromNumbers(0, 0, 0, 0),
        [PdfName.Create("Reference")] = new PdfArray(new PdfDictionary
        {
            [PdfName.Create("TransformMethod")] = PdfName.Create("DocMDP"),
            [PdfName.Create("TransformParams")] = new PdfDictionary { [PdfName.Create("P")] = PdfInteger.Get(2) },
        }),
    };

    // A widget that shows a signature: its appearance is not empty
    private static PdfDictionary CreateSignedWidget(PdfDocument document, PdfPage page, PdfReference parent, string? name)
    {
        var appearance = new PdfStream(new PdfDictionary { [PdfNames.Type] = PdfName.Create("XObject"), [PdfNames.Subtype] = PdfName.Create("Form"), [PdfName.Create("BBox")] = PdfArray.FromNumbers(0, 0, 100, 40) });
        appearance.SetData("0 g 0 0 100 40 re f"u8);
        var widget = new PdfDictionary
        {
            [PdfNames.Type] = PdfNames.Annot,
            [PdfNames.Subtype] = PdfName.Create("Widget"),
            [PdfNames.Rect] = PdfArray.FromNumbers(10, 10, 110, 50),
            [PdfNames.P] = page.Reference,
            [PdfNames.Parent] = parent,
            [PdfName.Create("AP")] = new PdfDictionary { [PdfNames.N] = document.Objects.Add(appearance) },
        };
        if (name is not null)
        {
            widget[PdfName.Create("T")] = PdfString.FromText(name);
        }

        return widget;
    }

    [Fact]
    public async Task Example_PrepareAndComplete()
    {
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var now = DateTimeOffset.UtcNow;
        using var certificateWithKey = new CertificateRequest("CN=Remote signer", key, HashAlgorithmName.SHA256).CreateSelfSigned(now.AddDays(-1), now.AddYears(1));
        using var certificate = X509CertificateLoader.LoadCertificate(certificateWithKey.RawData);
        using var authority = new TestTimestampAuthority(now);
        using var httpClient = new HttpClient(authority);
        var document = CreateDocument();

        #region PdfSigning_PrepareAndComplete
        // 1. Prepare the file and the data to sign, and keep the state until the signature value comes back
        var prepared = PdfSigner.PrepareSignature(document, new PdfSignatureOptions(certificate)
        {
            TimestampAuthority = new Uri("http://timestamp.example.com/"),
        });
        var hashToSign = prepared.Request.Hash.ToArray();
        var state = prepared.Export();

        // 2. The signing service signs the digest, possibly after the approval of the signer
        var signatureValue = key.SignHash(hashToSign);

        // 3. Complete the signature, later or in another process: the time stamp is requested now
        var restored = PdfPreparedSignature.Import(state);
        var result = await PdfSigner.CompleteSignatureAsync(restored, signatureValue, httpClient, XunitCancellationToken);
        var signed = result.File;
        #endregion

        Assert.True(result.IsTimestamped);
        Assert.Equal(1, authority.RequestCount);
        var signature = PdfSignatureVerifier.Verify(signed).Single();
        Assert.True(signature.IsValid, signature.Error);
        Assert.Equal(PdfSignatureLevel.BaselineT, signature.Level);
        Assert.Equal(PdfSignatureAlgorithm.Ecdsa, restored.Request.SignatureAlgorithm);
        Assert.Equal(state, restored.Export());
        Assert.Equal([new Uri("http://timestamp.example.com/")], restored.TimestampAuthorities);

        // A prepared signature can be completed again; the completion without client needs no time stamp
        var again = await PdfSigner.CompleteSignatureAsync(prepared, signatureValue, httpClient, XunitCancellationToken);
        Assert.True(PdfSignatureVerifier.Verify(again.File).Single().IsValid);
        Assert.Throws<ArgumentException>(() => PdfSigner.CompleteSignature(restored, signatureValue));
    }

    [Fact]
    public void PreparedSignaturesAreCheckedWhenImported()
    {
        using var certificate = CreateCertificate("rsa");
        var prepared = PdfSigner.PrepareSignature(CreateDocument(), new PdfSignatureOptions(certificate) { RsaSignaturePadding = RSASignaturePadding.Pss, HashAlgorithm = HashAlgorithmName.SHA384 });
        Assert.Equal(PdfSignatureAlgorithm.RsaPss, prepared.Request.SignatureAlgorithm);
        Assert.Equal(RSASignaturePadding.Pss, prepared.Request.RsaSignaturePadding);
        Assert.Equal(SHA384.HashData(prepared.Request.Data.Span), prepared.Request.Hash.ToArray());
        Assert.Empty(prepared.TimestampAuthorities);

        var state = prepared.Export();
        Assert.Throws<ArgumentException>(() => PdfPreparedSignature.Import([]));
        Assert.Throws<ArgumentException>(() => PdfPreparedSignature.Import(state.AsSpan(0, state.Length - 1)));

        // The placeholder of the signature must be in the file
        var corrupted = (byte[])state.Clone();
        corrupted[Encoding.Latin1.GetString(state).IndexOf("<0000", StringComparison.Ordinal) + 1] = (byte)'1';
        Assert.Throws<ArgumentException>(() => PdfPreparedSignature.Import(corrupted));

        using var rsa = certificate.GetRSAPrivateKey()!;
        var signatureValue = rsa.SignData(prepared.Request.Data.ToArray(), HashAlgorithmName.SHA384, RSASignaturePadding.Pss);
        Assert.Throws<CryptographicException>(() => PdfSigner.CompleteSignature(prepared, new byte[signatureValue.Length]));

        var signed = PdfSigner.CompleteSignature(PdfPreparedSignature.Import(state), signatureValue);
        var signature = PdfSignatureVerifier.Verify(signed).Single();
        Assert.True(signature.IsValid, signature.Error);
        Assert.Equal("2.16.840.1.101.3.4.2.2", DecodeWithContent(signed, signature).SignerInfos[0].DigestAlgorithm.Value);
    }

    [Fact]
    public async Task Example_TimestampFailover()
    {
        using var certificate = CreateCertificate("rsa");
        using var authority = new TestTimestampAuthority(new DateTimeOffset(2026, 1, 2, 3, 4, 5, TimeSpan.Zero));
        var first = new Uri("http://timestamp1.example.com/");
        var second = new Uri("http://timestamp2.example.com/");
        authority.FailingAuthorities.Add(first);
        using var httpClient = new HttpClient(authority);
        var document = CreateDocument();

        #region PdfSigning_TimestampFailover
        // The authorities are asked in order; when none answers, the signature is made without time stamp (PAdES B-B)
        var options = new PdfSignatureOptions(certificate)
        {
            TimestampAuthority = new Uri("http://timestamp1.example.com/"),
            FallbackTimestampAuthorities = { new Uri("http://timestamp2.example.com/") },
            ContinueWithoutTimestamp = true,
            HttpClient = httpClient,
        };
        var result = await PdfSigner.SignWithResultAsync(document, options, XunitCancellationToken);

        // TimestampAuthority is the authority that stamped the signature, TimestampFailures the errors of the others
        var isTimestamped = result.IsTimestamped;
        var signed = result.File;
        #endregion

        Assert.True(isTimestamped);
        Assert.Equal(second, result.TimestampAuthority);
        Assert.Equal(first, Assert.Single(result.TimestampFailures).Authority);
        Assert.IsType<HttpRequestException>(result.TimestampFailures[0].Exception);
        var signature = PdfSignatureVerifier.Verify(signed).Single();
        Assert.True(signature.IsTimestampValid);
        Assert.Equal(PdfSignatureLevel.BaselineT, signature.Level);

        // No authority answers: the signature has no time stamp
        authority.FailingAuthorities.Add(second);
        var withoutTimestamp = await PdfSigner.SignWithResultAsync(CreateDocument(), options, XunitCancellationToken);
        Assert.False(withoutTimestamp.IsTimestamped);
        Assert.Null(withoutTimestamp.TimestampAuthority);
        Assert.Equal([first, second], withoutTimestamp.TimestampFailures.Select(failure => failure.Authority));
        signature = PdfSignatureVerifier.Verify(withoutTimestamp.File).Single();
        Assert.True(signature.IsValid, signature.Error);
        Assert.Null(signature.IsTimestampValid);
        Assert.Equal(PdfSignatureLevel.BaselineB, signature.Level);

        // Without ContinueWithoutTimestamp: the error of the authority, or the errors of all of them
        var exception = await Assert.ThrowsAsync<AggregateException>(() => PdfSigner.SignAsync(CreateDocument(), new PdfSignatureOptions(certificate) { TimestampAuthority = first, FallbackTimestampAuthorities = { second }, HttpClient = httpClient }, XunitCancellationToken));
        Assert.HasCount(2, exception.InnerExceptions);
        await Assert.ThrowsAsync<HttpRequestException>(() => PdfSigner.SignAsync(CreateDocument(), new PdfSignatureOptions(certificate) { TimestampAuthority = first, HttpClient = httpClient }, XunitCancellationToken));
        Assert.Throws<ArgumentException>(() => PdfSigner.Sign(CreateDocument(), new PdfSignatureOptions(certificate) { FallbackTimestampAuthorities = { second } }));
    }

    [Theory]
    [InlineData(TestHttpFailure.NoResponse)]
    [InlineData(TestHttpFailure.ContentNeverEnds)]
    [InlineData(TestHttpFailure.ContentIsCut)]
    [InlineData(TestHttpFailure.ContentIsEndless)]
    [InlineData(TestHttpFailure.ContentIsAnnouncedTooLarge)]
    public async Task TheNextTimestampAuthorityIsTriedAfterAFailure(TestHttpFailure failure)
    {
        using var certificate = CreateCertificate("rsa");
        using var authority = new TestTimestampAuthority(new DateTimeOffset(2026, 1, 2, 3, 4, 5, TimeSpan.Zero));
        using var handler = new TestUnreliableHandler(authority);
        handler.Failures.Add("/first", failure);
        using var httpClient = new HttpClient(handler, disposeHandler: false) { Timeout = TimeSpan.FromSeconds(1) };
        var first = new Uri("http://timestamp.example.com/first");
        var second = new Uri("http://timestamp.example.com/second");

        var result = await PdfSigner.SignWithResultAsync(CreateDocument(), new PdfSignatureOptions(certificate) { TimestampAuthority = first, FallbackTimestampAuthorities = { second }, HttpClient = httpClient }, XunitCancellationToken);

        Assert.Equal(second, result.TimestampAuthority);
        var exception = Assert.Single(result.TimestampFailures).Exception;
        Assert.Equal(failure is TestHttpFailure.NoResponse or TestHttpFailure.ContentNeverEnds, exception is OperationCanceledException);
        Assert.Equal(failure is not (TestHttpFailure.NoResponse or TestHttpFailure.ContentNeverEnds), exception is HttpRequestException);
        Assert.True(PdfSignatureVerifier.Verify(result.File).Single().IsTimestampValid);
        Assert.True(handler.BytesRead <= 2 * 1024 * 1024);
    }

    [Fact]
    public async Task DocumentTimestampsTryTheAuthoritiesInOrder()
    {
        using var certificate = CreateCertificate("rsa");
        using var authority = new TestTimestampAuthority(new DateTimeOffset(2026, 1, 2, 3, 4, 5, TimeSpan.Zero));
        var first = new Uri("http://timestamp1.example.com/");
        var second = new Uri("http://timestamp2.example.com/");
        authority.FailingAuthorities.Add(first);
        using var httpClient = new HttpClient(authority);
        var signedFile = PdfSigner.Sign(CreateDocument(), new PdfSignatureOptions(certificate));

        var result = await PdfSigner.TimestampWithResultAsync(PdfDocument.Open(signedFile), new PdfTimestampOptions(first) { FallbackTimestampAuthorities = { second }, HttpClient = httpClient }, XunitCancellationToken);
        Assert.Equal(second, result.TimestampAuthority);
        Assert.Single(result.TimestampFailures);
        var signatures = PdfSignatureVerifier.Verify(result.File);
        Assert.HasCount(2, signatures);
        Assert.All(signatures, signature => Assert.True(signature.IsValid, signature.Error));
        Assert.Equal(PdfSignatureLevel.BaselineT, signatures[0].Level);
        Assert.Equal(PdfSignatureLevel.None, signatures[1].Level);

        // No authority answers: the file is returned without document time stamp
        authority.FailingAuthorities.Add(second);
        var options = new PdfTimestampOptions(first) { FallbackTimestampAuthorities = { second }, ContinueWithoutTimestamp = true, HttpClient = httpClient };
        var withoutTimestamp = await PdfSigner.TimestampWithResultAsync(PdfDocument.Open(signedFile), options, XunitCancellationToken);
        Assert.False(withoutTimestamp.IsTimestamped);
        Assert.HasCount(2, withoutTimestamp.TimestampFailures);
        Assert.Equal(signedFile, withoutTimestamp.File);

        await Assert.ThrowsAsync<AggregateException>(() => PdfSigner.TimestampAsync(PdfDocument.Open(signedFile), new PdfTimestampOptions(first) { FallbackTimestampAuthorities = { second }, HttpClient = httpClient }, XunitCancellationToken));
    }

    [Fact]
    public async Task Example_VerifyTrust()
    {
        using var pki = new TestCertificateAuthority();
        using var authority = new TestTimestampAuthority(DateTimeOffset.UtcNow);
        using var timestampClient = new HttpClient(authority);
        using var pkiClient = new HttpClient(pki, disposeHandler: false);
        var signedFile = await PdfSigner.SignAsync(CreateDocument(), new PdfSignatureOptions(pki.Signer) { TimestampAuthority = new Uri("http://timestamp.example.com/"), HttpClient = timestampClient }, XunitCancellationToken);
        var validationDataOptions = new PdfValidationDataOptions { DownloadMissingData = true, HttpClient = pkiClient };
        validationDataOptions.Certificates.Add(pki.Root);
        var file = await PdfSigner.AddValidationDataAsync(PdfDocument.Open(signedFile), validationDataOptions, XunitCancellationToken);
        var requestCount = pki.Requests.Count;
        var verificationOptions = new PdfSignatureVerificationOptions();
        verificationOptions.TrustedRoots.Add(pki.Root);
        verificationOptions.TrustedRoots.Add(authority.Certificate);
        var (isTrusted, signature) = CheckTrust(file, pki.Root, authority.Certificate);

        Assert.NotNull(signature);
        Assert.True(isTrusted, signature.ChainStatus.ToString());
        Assert.False(signature.CoversWholeDocument);
        var changedDocument = PdfDocument.Open(file);
        changedDocument.Pages[0].CreateContentBuilder().DrawText("Added", PdfFont.GetStandardFont(PdfStandardFont.Helvetica), 12, 60, 600);
        var changedSignature = PdfSignatureVerifier.Verify(SaveIncremental(changedDocument), options: null, verificationOptions).Single();
        Assert.True(changedSignature.IsValid);
        Assert.False(changedSignature.CoversWholeDocument);
        Assert.Contains(PdfModificationKind.Other, changedSignature.Modifications.Select(modification => modification.Kind));
        Assert.Equal(X509ChainStatusFlags.NoError, signature.ChainStatus);
        Assert.True(signature.IsTimestampTrusted);
        Assert.NotNull(signature.TimestampTime);
        Assert.Equal(signature.TimestampTime, signature.ValidationTime);
        Assert.Equal(PdfSignatureLevel.BaselineLT, signature.Level);
        Assert.False(signature.HasWeakAlgorithms);
        Assert.HasCount(requestCount, pki.Requests);

        // Without verification options, the trust is not checked
        var notChecked = PdfSignatureVerifier.Verify(file).Single();
        Assert.Null(notChecked.IsTrusted);
        Assert.Null(notChecked.ChainStatus);
        Assert.Null(notChecked.ValidationTime);
        Assert.Equal(PdfRevocationStatus.NotChecked, notChecked.RevocationStatus);
        Assert.Equal(PdfSignatureLevel.BaselineLT, notChecked.Level);

        // Another root: neither the signer nor the time stamp authority is trusted, and the signature is checked at the given time
        using var other = CreateCertificate("rsa");
        var otherOptions = new PdfSignatureVerificationOptions { VerificationTime = DateTimeOffset.UtcNow.AddMinutes(1) };
        otherOptions.TrustedRoots.Add(other);
        var untrusted = PdfSignatureVerifier.Verify(file, options: null, otherOptions).Single();
        Assert.True(untrusted.IsValid);
        Assert.False(untrusted.IsTrusted);
        Assert.False(untrusted.IsTimestampTrusted);
        Assert.NotEqual(X509ChainStatusFlags.NoError, untrusted.ChainStatus);
        Assert.Equal(otherOptions.VerificationTime, untrusted.ValidationTime);
    }

    private static (bool IsTrusted, PdfSignatureInfo? Signature) CheckTrust(byte[] file, X509Certificate2 trustedRoot, X509Certificate2 timestampRoot)
    {
        #region PdfSigning_VerifyTrust
        // The chains are built to the trusted roots at the time of the time stamp, and the revocation of their
        // certificates is checked offline with the OCSP responses and the revocation lists of the document
        var verificationOptions = new PdfSignatureVerificationOptions();
        verificationOptions.TrustedRoots.Add(trustedRoot);
        verificationOptions.TrustedRoots.Add(timestampRoot);

        // A document time stamp proves a date, not the agreement of a person: a document can have one without being signed
        var signature = PdfSignatureVerifier.Verify(file, options: null, verificationOptions).SingleOrDefault(item => !item.IsDocumentTimestamp);
        var isTrusted = signature is not null && signature.IsValid && signature.IsTrusted == true && signature.RevocationStatus == PdfRevocationStatus.Good

            // Without a certification, IsValid accepts every change made after the signature: the validation data and the
            // time stamps are the only ones accepted here
            && (signature.CoversWholeDocument || signature.Modifications.All(modification => modification.Kind is PdfModificationKind.ValidationData or PdfModificationKind.DocumentTimestamp));
        #endregion

        return (isTrusted, signature);
    }

    [Fact]
    public async Task ADocumentWithATimestampOnlyIsNotSigned()
    {
        using var pki = new TestCertificateAuthority();
        using var authority = new TestTimestampAuthority(DateTimeOffset.UtcNow);
        using var httpClient = new HttpClient(authority);
        var file = await PdfSigner.TimestampAsync(CreateDocument(), new PdfTimestampOptions(new Uri("http://timestamp.example.com/")) { HttpClient = httpClient }, XunitCancellationToken);
        var verificationOptions = new PdfSignatureVerificationOptions();
        verificationOptions.TrustedRoots.Add(authority.Certificate);

        // The time stamp is valid, trusted and covers the document: only its format tells that nobody signed it
        var timestamp = PdfSignatureVerifier.Verify(file, options: null, verificationOptions).Single();
        Assert.True(timestamp.IsDocumentTimestamp);
        Assert.True(timestamp.IsValid, timestamp.Error);
        Assert.True(timestamp.IsTrusted, timestamp.ChainStatus.ToString());
        Assert.True(timestamp.CoversWholeDocument);
        Assert.Equal(authority.Certificate.Thumbprint, timestamp.Certificate!.Thumbprint);

        var (isTrusted, signature) = CheckTrust(file, pki.Root, authority.Certificate);
        Assert.False(isTrusted);
        Assert.Null(signature);
        Assert.False(IsSignedByTrustedSigner(file, authority.Certificate));
    }

    [Theory]
    [InlineData(X509KeyUsageFlags.None, null, true)]
    [InlineData(X509KeyUsageFlags.DigitalSignature, null, true)]
    [InlineData(X509KeyUsageFlags.NonRepudiation, null, true)]
    [InlineData(X509KeyUsageFlags.DigitalSignature | X509KeyUsageFlags.KeyEncipherment, null, true)]
    [InlineData(X509KeyUsageFlags.KeyEncipherment, null, false)]
    [InlineData(X509KeyUsageFlags.KeyCertSign | X509KeyUsageFlags.CrlSign, null, false)]
    [InlineData(X509KeyUsageFlags.KeyEncipherment, EmailProtection, false)]
    [InlineData(X509KeyUsageFlags.None, AnyPurpose, true)]
    [InlineData(X509KeyUsageFlags.None, ServerAuthentication + " " + AnyPurpose, true)]
    [InlineData(X509KeyUsageFlags.NonRepudiation, EmailProtection, true)]
    [InlineData(X509KeyUsageFlags.DigitalSignature, ClientAuthentication + " " + EmailProtection, true)]
    [InlineData(X509KeyUsageFlags.DigitalSignature, "1.3.6.1.5.5.7.3.36", true)] // Document signing (RFC 9336)
    [InlineData(X509KeyUsageFlags.DigitalSignature, "1.3.6.1.4.1.311.10.3.12", true)] // Document signing (Microsoft)
    [InlineData(X509KeyUsageFlags.DigitalSignature, "1.2.840.113583.1.1.5", true)] // Authentic documents (Adobe)
    [InlineData(X509KeyUsageFlags.DigitalSignature, "1.3.6.1.5.5.7.3.3", true)] // Code signing
    [InlineData(X509KeyUsageFlags.DigitalSignature, ClientAuthentication, true)]
    [InlineData(X509KeyUsageFlags.DigitalSignature, ServerAuthentication, false)]
    [InlineData(X509KeyUsageFlags.DigitalSignature, ServerAuthentication + " " + ClientAuthentication, false)]
    [InlineData(X509KeyUsageFlags.DigitalSignature, Timestamping, false)]
    [InlineData(X509KeyUsageFlags.DigitalSignature, ClientAuthentication + " " + Timestamping, false)]
    [InlineData(X509KeyUsageFlags.DigitalSignature, OcspSigning, false)]
    [InlineData(X509KeyUsageFlags.DigitalSignature, Timestamping + " " + OcspSigning, false)]
    public void TheUsagesOfTheCertificateOfASignerAreChecked(X509KeyUsageFlags keyUsages, string? purposes, bool isTrusted)
    {
        using var pki = new TestCertificateAuthority();
        using var signer = pki.CreateSigner("CN=Other signer", 5, [TestCertificateAuthority.OcspUri.AbsoluteUri], [TestCertificateAuthority.IntermediateCrlUri.AbsoluteUri], keyUsages, purposes?.Split(' '));
        var signed = PdfSigner.Sign(CreateDocument(), new PdfSignatureOptions(signer));
        var verificationOptions = new PdfSignatureVerificationOptions();
        verificationOptions.TrustedRoots.Add(pki.Root);
        verificationOptions.ExtraCertificates.Add(pki.Intermediate);

        var signature = PdfSignatureVerifier.Verify(signed, options: null, verificationOptions).Single();
        Assert.True(signature.IsValid, signature.Error);
        Assert.Equal(isTrusted ? X509ChainStatusFlags.NoError : X509ChainStatusFlags.NotValidForUsage, signature.ChainStatus);
        Assert.Equal(isTrusted, signature.IsTrusted);
    }

    private const string AnyPurpose = "2.5.29.37.0";
    private const string ServerAuthentication = "1.3.6.1.5.5.7.3.1";
    private const string ClientAuthentication = "1.3.6.1.5.5.7.3.2";
    private const string EmailProtection = "1.3.6.1.5.5.7.3.4";
    private const string Timestamping = "1.3.6.1.5.5.7.3.8";
    private const string OcspSigning = "1.3.6.1.5.5.7.3.9";

    [Theory]
    [InlineData(Timestamping, true)]
    [InlineData(EmailProtection, false)]
    public async Task ATimestampAuthorityNeedsTheTimestampingPurpose(string purpose, bool isValid)
    {
        using var authority = new TestTimestampAuthority(DateTimeOffset.UtcNow);
        using var otherAuthority = new TestTimestampAuthority(DateTimeOffset.UtcNow, purpose);
        using var httpClient = new HttpClient(authority);
        var stamped = await PdfSigner.TimestampAsync(CreateDocument(), new PdfTimestampOptions(new Uri("http://timestamp.example.com/")) { HttpClient = httpClient }, XunitCancellationToken);
        var file = ReplaceSignature(stamped, content => otherAuthority.CreateToken(Rfc3161TimestampRequest.CreateFromData(content, HashAlgorithmName.SHA256)));

        var timestamp = PdfSignatureVerifier.Verify(file).Single();
        Assert.True(timestamp.IsDocumentTimestamp);
        Assert.Equal(isValid, timestamp.Error is null);
        Assert.Equal(isValid, timestamp.IsSignatureValid);
        Assert.Equal(isValid, timestamp.IsValid);
    }

    [Fact]
    public void ASignerWithoutRevocationDataHasAnUnknownRevocationStatus()
    {
        using var pki = new TestCertificateAuthority();
        var options = new PdfSignatureOptions(pki.Signer);
        options.Certificates.Add(pki.Intermediate);
        var signed = PdfSigner.Sign(CreateDocument(), options);
        var verificationOptions = new PdfSignatureVerificationOptions();
        verificationOptions.TrustedRoots.Add(pki.Root);

        var signature = PdfSignatureVerifier.Verify(signed, options: null, verificationOptions).Single();
        Assert.Equal(X509ChainStatusFlags.NoError, signature.ChainStatus);
        Assert.True(signature.IsTrusted);
        Assert.Equal(PdfRevocationStatus.Unknown, signature.RevocationStatus);
        Assert.Null(signature.IsTimestampTrusted);
        Assert.Equal(PdfSignatureLevel.BaselineB, signature.Level);
        Assert.Empty(pki.Requests);

        // Without the intermediate authority, the chain is partial unless the options give it
        var withoutIntermediate = PdfSigner.Sign(CreateDocument(), new PdfSignatureOptions(pki.Signer));
        Assert.False(PdfSignatureVerifier.Verify(withoutIntermediate, options: null, verificationOptions).Single().IsTrusted);
        verificationOptions.ExtraCertificates.Add(pki.Intermediate);
        Assert.True(PdfSignatureVerifier.Verify(withoutIntermediate, options: null, verificationOptions).Single().IsTrusted);
    }

    [Theory]
    [InlineData("ocsp")]
    [InlineData("crl")]
    [InlineData("signed-attribute")]
    public async Task RevokedSignersAreNotTrusted(string evidence)
    {
        using var pki = new TestCertificateAuthority { SignerRevoked = true, FailOcsp = evidence == "crl" };
        using var authority = new TestTimestampAuthority(DateTimeOffset.UtcNow);
        using var timestampClient = new HttpClient(authority);
        using var pkiClient = new HttpClient(pki, disposeHandler: false);
        byte[] file;
        if (evidence == "signed-attribute")
        {
            // adbe-revocationInfoArchival: the revocation lists are a signed attribute of the signature
            var signed = PdfSigner.Sign(CreateDocument(), new PdfSignatureOptions(pki.Signer) { ReservedSize = 16384 });
            file = ReplaceSignature(signed, content =>
            {
                var cms = new SignedCms(new ContentInfo(content), detached: true);
                var signer = new CmsSigner(pki.Signer) { DigestAlgorithm = new Oid("2.16.840.1.101.3.4.2.1"), IncludeOption = X509IncludeOption.EndCertOnly };
                signer.Certificates.Add(pki.Intermediate);
                signer.SignedAttributes.Add(new AsnEncodedData("1.2.840.113549.1.9.16.2.47", EncodeSigningCertificateV2(pki.Signer)));
                signer.SignedAttributes.Add(new AsnEncodedData("1.2.840.113583.1.1.8", EncodeRevocationInfoArchival(pki.IntermediateCrlWithRevokedSigner, pki.RootCrl)));
                cms.ComputeSignature(signer, silent: true);
                return cms.Encode();
            });
        }
        else
        {
            var signed = await PdfSigner.SignAsync(CreateDocument(), new PdfSignatureOptions(pki.Signer) { TimestampAuthority = new Uri("http://timestamp.example.com/"), HttpClient = timestampClient }, XunitCancellationToken);
            var validationDataOptions = new PdfValidationDataOptions { DownloadMissingData = true, HttpClient = pkiClient };
            validationDataOptions.Certificates.Add(pki.Root);
            file = await PdfSigner.AddValidationDataAsync(PdfDocument.Open(signed), validationDataOptions, XunitCancellationToken);
            Assert.HasCount(evidence == "ocsp" ? 1 : 0, PdfSignatureVerifier.GetValidationData(file).OcspResponses);
        }

        var verificationOptions = new PdfSignatureVerificationOptions();
        verificationOptions.TrustedRoots.Add(pki.Root);
        verificationOptions.TrustedRoots.Add(authority.Certificate);
        var signature = PdfSignatureVerifier.Verify(file, options: null, verificationOptions).Single();
        Assert.True(signature.IsValid, signature.Error);
        Assert.Equal(X509ChainStatusFlags.NoError, signature.ChainStatus);
        Assert.Equal(PdfRevocationStatus.Revoked, signature.RevocationStatus);
        Assert.False(signature.IsTrusted);

        if (evidence == "signed-attribute")
        {
            // Checked before its revocation, the signer is trusted
            var before = new PdfSignatureVerificationOptions { VerificationTime = pki.RevocationTime.AddMinutes(-1) };
            before.TrustedRoots.Add(pki.Root);
            signature = PdfSignatureVerifier.Verify(file, options: null, before).Single();
            Assert.Equal(PdfRevocationStatus.Good, signature.RevocationStatus);
            Assert.True(signature.IsTrusted);
        }
    }

    [Theory]
    [InlineData("complete", PdfRevocationStatus.Good)]
    [InlineData("distribution-point", PdfRevocationStatus.Good)]
    [InlineData("user-certificates", PdfRevocationStatus.Good)]
    [InlineData("unknown-extension", PdfRevocationStatus.Good)]
    [InlineData("unknown-critical-extension", PdfRevocationStatus.Unknown)]
    [InlineData("unknown-critical-entry-extension", PdfRevocationStatus.Unknown)]
    [InlineData("malformed-extension", PdfRevocationStatus.Unknown)]
    [InlineData("other-distribution-point", PdfRevocationStatus.Unknown)]
    [InlineData("issuer-distribution-point", PdfRevocationStatus.Unknown)]
    [InlineData("authority-certificates", PdfRevocationStatus.Unknown)]
    [InlineData("attribute-certificates", PdfRevocationStatus.Unknown)]
    [InlineData("some-reasons", PdfRevocationStatus.Unknown)]
    [InlineData("indirect", PdfRevocationStatus.Unknown)]
    [InlineData("delta", PdfRevocationStatus.Unknown)]
    [InlineData("future", PdfRevocationStatus.Unknown)]
    public async Task OnlyARevocationListThatIsAboutTheCertificateSaysThatItIsGood(string list, PdfRevocationStatus expected)
    {
        using var pki = new TestCertificateAuthority { FailOcsp = true };
        using var other = pki.CreateSigner("CN=Other signer", 5, [], [TestCertificateAuthority.IntermediateCrlUri.AbsoluteUri]);
        var now = DateTimeOffset.UtcNow;
        var address = TestCertificateAuthority.IntermediateCrlUri.AbsoluteUri;
        byte[] CreateCrl(X509Certificate2 revoked) => list switch
        {
            "complete" => pki.CreateIntermediateCrl(now, now.AddDays(7), revoked),
            "future" => pki.CreateIntermediateCrl(now.AddYears(10), now.AddYears(11), revoked),
            "unknown-critical-entry-extension" => pki.AddCrlExtensions(pki.CreateIntermediateCrl(now, now.AddDays(7), revoked), [], [new X509Extension("1.2.3.4", [0x05, 0x00], critical: true)]),
            _ => pki.AddCrlExtensions(pki.CreateIntermediateCrl(now, now.AddDays(7), revoked), [list switch
            {
                "distribution-point" => TestCertificateAuthority.CreateIssuingDistributionPoint(address),
                "user-certificates" => TestCertificateAuthority.CreateIssuingDistributionPoint(address, 1),
                "unknown-extension" => new X509Extension("1.2.3.4", [0x05, 0x00], critical: false),
                "unknown-critical-extension" => new X509Extension("1.2.3.4", [0x05, 0x00], critical: true),
                "malformed-extension" => new X509Extension("2.5.29.28", [0x05, 0x00], critical: true),
                "other-distribution-point" => TestCertificateAuthority.CreateIssuingDistributionPoint("http://pki.example.com/other.crl"),
                "issuer-distribution-point" => new X509Extension("2.5.29.28", CreateIssuerDistributionPoint(pki.Intermediate), critical: true),
                "authority-certificates" => TestCertificateAuthority.CreateIssuingDistributionPoint(address: null, 2),
                "attribute-certificates" => TestCertificateAuthority.CreateIssuingDistributionPoint(address: null, 5),
                "some-reasons" => TestCertificateAuthority.CreateIssuingDistributionPoint(address, 3),
                "indirect" => TestCertificateAuthority.CreateIssuingDistributionPoint(address, 4),
                "delta" => new X509Extension("2.5.29.27", [0x02, 0x01, 0x01], critical: true),
                _ => throw new InvalidOperationException(list),
            }]),
        };

        var signOptions = new PdfSignatureOptions(pki.Signer);
        signOptions.Certificates.Add(pki.Intermediate);
        var signed = PdfSigner.Sign(CreateDocument(), signOptions);
        var signature = Verify(AddValidationData(CreateCrl(other)));
        Assert.True(signature.IsValid, signature.Error);
        Assert.Equal(expected, signature.RevocationStatus);
        Assert.True(signature.IsTrusted);

        // An entry of the list counts whatever the certificates the list is about
        signature = Verify(AddValidationData(CreateCrl(pki.Signer)));
        Assert.Equal(PdfRevocationStatus.Revoked, signature.RevocationStatus);
        Assert.False(signature.IsTrusted);

        // The list that is about the certificate is downloaded when the one of the document is not
        pki.IntermediateCrl = pki.CreateIntermediateCrl(now, now.AddDays(7), pki.Signer);
        using var httpClient = new HttpClient(pki, disposeHandler: false);
        var file = await PdfSigner.AddValidationDataAsync(PdfDocument.Open(AddValidationData(CreateCrl(other))), new PdfValidationDataOptions { DownloadMissingData = true, HttpClient = httpClient }, XunitCancellationToken);
        Assert.Equal(expected == PdfRevocationStatus.Good ? 0 : 1, pki.Requests.Count(request => request == "GET " + address));
        Assert.Equal(expected == PdfRevocationStatus.Good ? PdfRevocationStatus.Good : PdfRevocationStatus.Revoked, Verify(file).RevocationStatus);

        byte[] AddValidationData(byte[] crl)
        {
            var options = new PdfValidationDataOptions();
            options.Certificates.Add(pki.Root);
            options.CertificateRevocationLists.Add(crl);
            options.CertificateRevocationLists.Add(pki.RootCrl);
            return PdfSigner.AddValidationData(PdfDocument.Open(signed), options);
        }

        PdfSignatureInfo Verify(byte[] file)
        {
            var options = new PdfSignatureVerificationOptions();
            options.TrustedRoots.Add(pki.Root);
            return PdfSignatureVerifier.Verify(file, options: null, options).Single();
        }
    }

    // An authority that renews its key issues a certificate with its own name, signed by its old key: it is not a root
    [Theory]
    [InlineData(false, true)]
    [InlineData(true, true)]
    [InlineData(true, false)]
    public void TheRevocationOfASelfIssuedIntermediateCertificateIsChecked(bool isSelfIssued, bool hasKeyIdentifiers)
    {
        using var pki = new TestCertificateAuthority(hasSelfIssuedIntermediate: isSelfIssued, hasKeyIdentifiers: hasKeyIdentifiers);
        var signOptions = new PdfSignatureOptions(pki.Signer);
        signOptions.Certificates.Add(pki.Intermediate);
        var signed = PdfSigner.Sign(CreateDocument(), signOptions);
        var intermediateCrl = pki.IntermediateCrl;

        var signature = Verify(pki, AddValidationData(pki, signed, intermediateCrl, pki.RootCrl));
        Assert.Equal(PdfRevocationStatus.Good, signature.RevocationStatus);
        AssertIsTrusted();
        Assert.True(HasValidationData(intermediateCrl, pki.RootCrl));

        // Nothing gives the status of the intermediate certificate
        signature = Verify(pki, AddValidationData(pki, signed, intermediateCrl));
        Assert.Equal(PdfRevocationStatus.Unknown, signature.RevocationStatus);
        AssertIsTrusted();

        signature = Verify(pki, AddValidationData(pki, signed, intermediateCrl, pki.CreateRootCrlWithRevokedIntermediate()));
        Assert.Equal(PdfRevocationStatus.Revoked, signature.RevocationStatus);
        Assert.False(signature.IsTrusted);

        Assert.False(HasValidationData());

        // Windows and OpenSSL take a self-issued certificate without authority key identifier for a root, which is not trusted
        void AssertIsTrusted()
        {
            if (hasKeyIdentifiers)
            {
                Assert.True(signature.IsTrusted);
            }
        }

        bool HasValidationData(params byte[][] crls)
        {
            using var collector = new ValidationDataCollector();
            collector.AddCertificate(pki.Root);
            foreach (var crl in crls)
            {
                collector.AddCertificateRevocationList(crl);
            }

            return collector.HasValidationData(signature.Contents);
        }
    }

    [Theory]
    [InlineData(false, true)]
    [InlineData(true, true)]
    [InlineData(true, false)]
    public async Task TheRevocationDataOfASelfIssuedIntermediateCertificateIsDownloaded(bool isSelfIssued, bool hasKeyIdentifiers)
    {
        using var pki = new TestCertificateAuthority(hasSelfIssuedIntermediate: isSelfIssued, hasKeyIdentifiers: hasKeyIdentifiers);
        var signOptions = new PdfSignatureOptions(pki.Signer);
        signOptions.Certificates.Add(pki.Intermediate);
        var signed = PdfSigner.Sign(CreateDocument(), signOptions);
        using var httpClient = new HttpClient(pki, disposeHandler: false);
        foreach (var isRevoked in new[] { false, true })
        {
            if (isRevoked)
            {
                pki.RootCrl = pki.CreateRootCrlWithRevokedIntermediate();
            }

            pki.Requests.Clear();
            var options = new PdfValidationDataOptions { DownloadMissingData = true, HttpClient = httpClient };
            options.Certificates.Add(pki.Root);
            var signature = Verify(pki, await PdfSigner.AddValidationDataAsync(PdfDocument.Open(signed), options, XunitCancellationToken));
            Assert.Contains("GET " + TestCertificateAuthority.RootCrlUri.AbsoluteUri, pki.Requests);
            Assert.Equal(isRevoked ? PdfRevocationStatus.Revoked : PdfRevocationStatus.Good, signature.RevocationStatus);
            if (isRevoked || hasKeyIdentifiers)
            {
                Assert.Equal(!isRevoked, signature.IsTrusted);
            }
        }
    }

    private static byte[] AddValidationData(TestCertificateAuthority pki, byte[] signed, params byte[][] crls)
    {
        var options = new PdfValidationDataOptions();
        options.Certificates.Add(pki.Root);
        foreach (var crl in crls)
        {
            options.CertificateRevocationLists.Add(crl);
        }

        return PdfSigner.AddValidationData(PdfDocument.Open(signed), options);
    }

    private static PdfSignatureInfo Verify(TestCertificateAuthority pki, byte[] file)
    {
        var options = new PdfSignatureVerificationOptions();
        options.TrustedRoots.Add(pki.Root);
        return PdfSignatureVerifier.Verify(file, options: null, options).Single();
    }

    /// <summary>An <c>issuingDistributionPoint</c> whose name is the one of the issuer: the certificates without distribution points have it (RFC 5280, 6.3.3).</summary>
    private static byte[] CreateIssuerDistributionPoint(X509Certificate2 issuer)
    {
        var tag = new Asn1Tag(TagClass.ContextSpecific, 0, isConstructed: true);
        var writer = new AsnWriter(AsnEncodingRules.DER);
        using (writer.PushSequence())
        using (writer.PushSequence(tag))
        using (writer.PushSequence(tag))
        using (writer.PushSequence(new Asn1Tag(TagClass.ContextSpecific, 4, isConstructed: true)))
        {
            writer.WriteEncodedValue(issuer.SubjectName.RawData);
        }

        return writer.Encode();
    }

    [Theory]
    [InlineData("crl", null, PdfRevocationStatus.Unknown)]
    [InlineData("crl", -20, PdfRevocationStatus.Good)]
    [InlineData("crl", -1, PdfRevocationStatus.Unknown)]
    [InlineData("ocsp", null, PdfRevocationStatus.Unknown)]
    [InlineData("ocsp", -20, PdfRevocationStatus.Good)]
    [InlineData("ocsp", -1, PdfRevocationStatus.Unknown)]
    public async Task EvidenceIssuedAfterTheEndOfACertificateIsUsedWhenItKeepsTheExpiredCertificates(string evidence, int? keptSinceHours, PdfRevocationStatus expected)
    {
        // The certificate expired 10 hours ago; its authority can have removed it from its lists since
        var now = DateTimeOffset.UtcNow;
        using var pki = new TestCertificateAuthority { FailOcsp = evidence == "crl", FailCrls = false };
        using var signer = pki.CreateSigner("CN=Expired signer", 6, [TestCertificateAuthority.OcspUri.AbsoluteUri], [TestCertificateAuthority.IntermediateCrlUri.AbsoluteUri], notAfter: now.AddHours(-10));
        pki.IntermediateCrl = pki.CreateIntermediateCrl(now.AddDays(-3), now.AddDays(-2));
        if (keptSinceHours is { } hours)
        {
            var writer = new AsnWriter(AsnEncodingRules.DER);
            writer.WriteGeneralizedTime(now.AddHours(hours), omitFractionalSeconds: true);
            pki.OcspSingleExtensions.Add(new X509Extension("1.3.6.1.5.5.7.48.1.6", writer.Encode(), critical: false));
            if (evidence == "crl")
            {
                pki.IntermediateCrl = pki.AddCrlExtensions(pki.CreateIntermediateCrl(now, now.AddDays(7)), [new X509Extension("2.5.29.60", writer.Encode(), critical: false)]);
            }
        }
        else if (evidence == "crl")
        {
            pki.IntermediateCrl = pki.CreateIntermediateCrl(now, now.AddDays(7));
        }

        using var httpClient = new HttpClient(pki, disposeHandler: false);
        var validationDataOptions = new PdfValidationDataOptions { DownloadMissingData = true, HttpClient = httpClient };
        validationDataOptions.Certificates.Add(pki.Root);
        var file = await PdfSigner.AddValidationDataAsync(PdfDocument.Open(PdfSigner.Sign(CreateDocument(), new PdfSignatureOptions(signer))), validationDataOptions, XunitCancellationToken);
        var options = new PdfSignatureVerificationOptions { VerificationTime = now.AddHours(-12) };
        options.TrustedRoots.Add(pki.Root);
        var signature = PdfSignatureVerifier.Verify(file, options: null, options).Single();
        Assert.True(signature.IsValid, signature.Error);
        Assert.Equal(expected, signature.RevocationStatus);
    }

    [Theory]
    [InlineData("known-extension", PdfRevocationStatus.Good)]
    [InlineData("response-extension", PdfRevocationStatus.Unknown)]
    [InlineData("single-extension", PdfRevocationStatus.Unknown)]
    [InlineData("future", PdfRevocationStatus.Unknown)]
    [InlineData("revoked-responder", PdfRevocationStatus.Unknown)]
    public async Task AnOcspResponseSaysThatACertificateIsGoodWhenAllItsPartsAreKnown(string response, PdfRevocationStatus expected)
    {
        using var pki = new TestCertificateAuthority();
        switch (response)
        {
            case "known-extension":
                pki.OcspResponseExtensions.Add(new X509Extension("1.3.6.1.5.5.7.48.1.2", [0x04, 0x01, 0x01], critical: true));
                break;
            case "response-extension":
                pki.OcspResponseExtensions.Add(new X509Extension("1.2.3.4", [0x05, 0x00], critical: true));
                break;
            case "single-extension":
                pki.OcspSingleExtensions.Add(new X509Extension("1.2.3.4", [0x05, 0x00], critical: true));
                break;
            case "future":
                pki.OcspTime = DateTimeOffset.UtcNow.AddYears(10);
                break;
        }

        // The list revokes the responder only when it is asked to, and is too old to give the status of the signer
        var now = DateTimeOffset.UtcNow;
        pki.IntermediateCrl = response == "revoked-responder"
            ? pki.CreateIntermediateCrl(now.AddDays(-2), now.AddDays(-1), pki.Responder)
            : pki.CreateIntermediateCrl(now.AddDays(-2), now.AddDays(-1));
        using var httpClient = new HttpClient(pki, disposeHandler: false);
        var options = new PdfValidationDataOptions { DownloadMissingData = true, HttpClient = httpClient };
        options.Certificates.Add(pki.Root);
        options.CertificateRevocationLists.Add(pki.IntermediateCrl);
        options.CertificateRevocationLists.Add(pki.RootCrl);
        var signed = PdfSigner.Sign(CreateDocument(), new PdfSignatureOptions(pki.Signer));
        var file = await PdfSigner.AddValidationDataAsync(PdfDocument.Open(signed), options, XunitCancellationToken);
        var signature = Verify(file);
        Assert.True(signature.IsValid, signature.Error);
        Assert.Equal(expected, signature.RevocationStatus);
        Assert.True(signature.IsTrusted);
        Assert.Equal(expected == PdfRevocationStatus.Good ? 0 : 1, pki.Requests.Count(request => request == "GET " + TestCertificateAuthority.IntermediateCrlUri));

        // The evidence of the document does not prevent the download of a list that gives the status
        pki.IntermediateCrl = pki.IntermediateCrlWithRevokedSigner;
        file = await PdfSigner.AddValidationDataAsync(PdfDocument.Open(file), options, XunitCancellationToken);
        Assert.Equal(expected == PdfRevocationStatus.Good ? PdfRevocationStatus.Good : PdfRevocationStatus.Revoked, Verify(file).RevocationStatus);

        // A response that revokes the certificate counts in every case
        pki.SignerRevoked = true;
        file = await PdfSigner.AddValidationDataAsync(PdfDocument.Open(signed), options, XunitCancellationToken);
        Assert.Equal(PdfRevocationStatus.Revoked, Verify(file).RevocationStatus);

        PdfSignatureInfo Verify(byte[] data)
        {
            var verificationOptions = new PdfSignatureVerificationOptions();
            verificationOptions.TrustedRoots.Add(pki.Root);
            return PdfSignatureVerifier.Verify(data, options: null, verificationOptions).Single();
        }
    }

    [Theory]
    [InlineData(PdfRevocationStatus.Good, false, X509ChainStatusFlags.Revoked, PdfRevocationStatus.Revoked)]
    [InlineData(PdfRevocationStatus.Good, false, X509ChainStatusFlags.Revoked | X509ChainStatusFlags.OfflineRevocation, PdfRevocationStatus.Revoked)]
    [InlineData(PdfRevocationStatus.Good, false, X509ChainStatusFlags.RevocationStatusUnknown, PdfRevocationStatus.Good)]
    [InlineData(PdfRevocationStatus.Good, false, X509ChainStatusFlags.NoError, PdfRevocationStatus.Good)]
    [InlineData(PdfRevocationStatus.Good, true, X509ChainStatusFlags.Revoked, PdfRevocationStatus.Good)]
    [InlineData(PdfRevocationStatus.Good, true, X509ChainStatusFlags.Revoked | X509ChainStatusFlags.OfflineRevocation, PdfRevocationStatus.Good)]
    [InlineData(PdfRevocationStatus.Good, true, X509ChainStatusFlags.NoError, PdfRevocationStatus.Good)]
    [InlineData(PdfRevocationStatus.Revoked, false, X509ChainStatusFlags.NoError, PdfRevocationStatus.Revoked)]
    [InlineData(PdfRevocationStatus.Unknown, false, X509ChainStatusFlags.Revoked, PdfRevocationStatus.Revoked)]
    [InlineData(PdfRevocationStatus.Unknown, false, X509ChainStatusFlags.NoError, PdfRevocationStatus.Good)]
    [InlineData(PdfRevocationStatus.Unknown, false, X509ChainStatusFlags.RevocationStatusUnknown, PdfRevocationStatus.Unknown)]
    [InlineData(PdfRevocationStatus.Unknown, false, X509ChainStatusFlags.OfflineRevocation, PdfRevocationStatus.Unknown)]
    public void ARevocationOfTheOnlineCheckReplacesTheStatusThatTheDocumentDoesNotProve(PdfRevocationStatus status, bool isProven, X509ChainStatusFlags online, PdfRevocationStatus expected)
        => Assert.Equal(expected, SignatureTrustEvaluator.AddOnlineStatus(new CertificateRevocation(status, isProven), online).Status);

    [Fact]
    public void TheRevocationsOfTheOnlineCheckAreTheOnesOfTheirCertificates()
    {
        const X509ChainStatusFlags Revoked = X509ChainStatusFlags.Revoked;
        const X509ChainStatusFlags Unknown = X509ChainStatusFlags.RevocationStatusUnknown;
        var signer = new CertificateRevocation(PdfRevocationStatus.Good, IsProven: true);
        var authority = new CertificateRevocation(PdfRevocationStatus.Unknown);
        var root = new CertificateRevocation(PdfRevocationStatus.Good);

        // The signer was revoked after the validation time, and the document has no evidence for the authority
        Check([Revoked, X509ChainStatusFlags.NoError, X509ChainStatusFlags.NoError], Revoked, isChainRevoked: false, PdfRevocationStatus.Good, PdfRevocationStatus.Good, PdfRevocationStatus.Good);
        Check([Revoked, Unknown, X509ChainStatusFlags.NoError], Revoked | Unknown, isChainRevoked: false, PdfRevocationStatus.Good, PdfRevocationStatus.Unknown, PdfRevocationStatus.Good);
        Check([X509ChainStatusFlags.NoError, Revoked, X509ChainStatusFlags.NoError], Revoked, isChainRevoked: false, PdfRevocationStatus.Good, PdfRevocationStatus.Revoked, PdfRevocationStatus.Good);
        Check([X509ChainStatusFlags.NoError, X509ChainStatusFlags.NoError, Revoked], Revoked, isChainRevoked: false, PdfRevocationStatus.Good, PdfRevocationStatus.Good, PdfRevocationStatus.Revoked);

        // The certificate that is revoked is not known, or it is not one of the chain
        Check([X509ChainStatusFlags.NoError, X509ChainStatusFlags.NoError, X509ChainStatusFlags.NoError], Revoked, isChainRevoked: true, PdfRevocationStatus.Good, PdfRevocationStatus.Good, PdfRevocationStatus.Good);
        Check([X509ChainStatusFlags.NoError, null, null], Revoked, isChainRevoked: true, PdfRevocationStatus.Good, PdfRevocationStatus.Unknown, PdfRevocationStatus.Good);
        Check([X509ChainStatusFlags.NoError, null, null], X509ChainStatusFlags.NoError, isChainRevoked: false, PdfRevocationStatus.Good, PdfRevocationStatus.Unknown, PdfRevocationStatus.Good);

        void Check(X509ChainStatusFlags?[] online, X509ChainStatusFlags chain, bool isChainRevoked, params PdfRevocationStatus[] expected)
        {
            CertificateRevocation[] statuses = [signer, authority, root];
            Assert.Equal(isChainRevoked, SignatureTrustEvaluator.AddOnlineStatuses(statuses, online, chain));
            Assert.Equal(expected, statuses.Select(status => status.Status));
        }
    }

    [Theory]
    [InlineData(-3, -2, false)] // Before the revocation
    [InlineData(-3, 0, false)]
    [InlineData(-3, -3, true)]
    [InlineData(-3, -4, true)]
    [InlineData(0, -2, true)] // Issued after the revocation, which is after the validation time
    public async Task EvidenceIssuedAtOrAfterTheValidationTimeProvesThatACertificateWasNotRevoked(int issuedHours, int validationHours, bool isProven)
    {
        var now = new DateTimeOffset(DateTimeOffset.UtcNow.Ticks / TimeSpan.TicksPerSecond * TimeSpan.TicksPerSecond, TimeSpan.Zero);
        var issued = now.AddHours(issuedHours);
        using var pki = new TestCertificateAuthority { OcspTime = issued, SignerRevoked = issuedHours == 0 };
        var list = CertificateRevocationListData.TryRead(pki.CreateIntermediateCrl(issued, now.AddDays(7), issuedHours == 0 ? [pki.Signer] : []))!;
        var oldList = CertificateRevocationListData.TryRead(pki.CreateIntermediateCrl(now.AddHours(-20), now.AddDays(7)))!;
        using var httpClient = new HttpClient(pki, disposeHandler: false);
        var options = new PdfValidationDataOptions { DownloadMissingData = true, HttpClient = httpClient };
        options.Certificates.Add(pki.Root);
        var file = await PdfSigner.AddValidationDataAsync(PdfDocument.Open(PdfSigner.Sign(CreateDocument(), new PdfSignatureOptions(pki.Signer))), options, XunitCancellationToken);
        var responses = PdfSignatureVerifier.GetValidationData(file).OcspResponses.Select(data => OcspResponseData.TryRead(data)!).ToList();
        Assert.NotEmpty(responses);

        var time = now.AddHours(validationHours);
        var expected = new CertificateRevocation(PdfRevocationStatus.Good, isProven);
        using var evaluator = new SignatureTrustEvaluator(new PdfSignatureVerificationOptions(), new PdfValidationData());
        Assert.Equal(expected, GetStatus([list], []));
        Assert.Equal(expected, GetStatus([oldList, list], []));
        Assert.Equal(expected, GetStatus([list, oldList], []));
        Assert.Equal(expected, GetStatus([], responses));
        Assert.Equal(expected, GetStatus([oldList], responses));
        Assert.Equal(new CertificateRevocation(PdfRevocationStatus.Good), GetStatus([oldList], []));
        Assert.Equal(new CertificateRevocation(PdfRevocationStatus.Unknown), GetStatus([], []));

        CertificateRevocation GetStatus(List<CertificateRevocationListData> lists, List<OcspResponseData> ocsps)
            => evaluator.GetRevocationStatus(pki.Signer, pki.Intermediate, time, new SignatureTrustEvaluator.Evidence([pki.Responder], lists, ocsps), XunitCancellationToken);
    }

    [Fact]
    public void ASignatureWhoseCertificateHasAMalformedKeyIsNotValid()
    {
        // The modulus of the key is not an INTEGER
        using var pki = new TestCertificateAuthority();
        byte[] key = [0x30, 0x82, 0x01, 0x0A, 0x02, 0x82, 0x01, 0x01];
        byte[] malformedKey = [0x30, 0x82, 0x01, 0x0A, 0x03, 0x82, 0x01, 0x01];
        using var issuer = X509CertificateLoader.LoadCertificate(Replace(pki.Intermediate.RawData, key, malformedKey));
        Assert.True(X509Signature.IsSignedBy(pki.Signer, pki.Intermediate));
        Assert.False(X509Signature.IsSignedBy(pki.Signer, issuer));
        // OpenSSL throws a derived type
        Assert.ThrowsAny<CryptographicException>(() => X509Signature.OpenRSAPublicKey(issuer));

        var signed = PdfSigner.Sign(CreateDocument(), new PdfSignatureOptions(pki.Signer));
        var hexadecimalKey = Encoding.ASCII.GetBytes(Convert.ToHexString(pki.Signer.RawData));
        var file = Replace(signed, hexadecimalKey, Replace(hexadecimalKey, Encoding.ASCII.GetBytes(Convert.ToHexString(key)), Encoding.ASCII.GetBytes(Convert.ToHexString(malformedKey))));
        var signature = Assert.Single(PdfSignatureVerifier.Verify(file));
        Assert.Null(signature.Error);
        Assert.True(signature.IsDocumentIntact);
        Assert.False(signature.IsSignatureValid);

        static byte[] Replace(byte[] data, byte[] value, byte[] replacement)
        {
            var index = data.AsSpan().IndexOf(value);
            Assert.True(index >= 0);
            return [.. data.AsSpan(0, index), .. replacement, .. data.AsSpan(index + value.Length)];
        }
    }

    [Fact]
    public async Task TheSignatureOfACertificateWithAnUnreadableExtensionIsNotTrusted()
    {
        using var pki = new TestCertificateAuthority();
        using var httpClient = new HttpClient(pki, disposeHandler: false);
        var signed = PdfSigner.Sign(CreateDocument(), new PdfSignatureOptions(pki.Signer));
        var file = ReplaceCertificate(signed, pki.Signer.RawData);

        var options = new PdfSignatureVerificationOptions();
        options.TrustedRoots.Add(pki.Root);
        options.ExtraCertificates.Add(pki.Intermediate);
        Assert.True(PdfSignatureVerifier.Verify(signed, options: null, options).Single().IsTrusted);
        var signature = PdfSignatureVerifier.Verify(file, options: null, options).Single();
        Assert.False(signature.IsTrusted);

        var validationDataOptions = new PdfValidationDataOptions { DownloadMissingData = true, HttpClient = httpClient };
        validationDataOptions.Certificates.Add(pki.Root);
        var withValidationData = await PdfSigner.AddValidationDataAsync(PdfDocument.Open(file), validationDataOptions, XunitCancellationToken);
        Assert.False(PdfSignatureVerifier.Verify(withValidationData, options: null, options).Single().IsTrusted);
    }

    [Fact]
    public async Task ACertificateWithAnUnreadableExtensionIsNotAnEvidence()
    {
        // The certificate of the OCSP responder is embedded in the signature: its extension gives the usage of the responder
        using var pki = new TestCertificateAuthority();
        using var httpClient = new HttpClient(pki, disposeHandler: false);
        var signatureOptions = new PdfSignatureOptions(pki.Signer);
        signatureOptions.Certificates.Add(pki.Intermediate);
        signatureOptions.Certificates.Add(pki.Responder);
        var signed = PdfSigner.Sign(CreateDocument(), signatureOptions);
        var file = ReplaceCertificate(signed, pki.Responder.RawData);

        var options = new PdfSignatureVerificationOptions();
        options.TrustedRoots.Add(pki.Root);
        var validationDataOptions = new PdfValidationDataOptions { DownloadMissingData = true, HttpClient = httpClient };
        validationDataOptions.Certificates.Add(pki.Root);
        var withValidationData = await PdfSigner.AddValidationDataAsync(PdfDocument.Open(file), validationDataOptions, XunitCancellationToken);
        var signature = PdfSignatureVerifier.Verify(withValidationData, options: null, options).Single(item => !item.IsDocumentTimestamp);
        if (OperatingSystem.IsWindows())
        {
            // The signature is checked without this certificate: the OCSP response has another copy of it
            Assert.True(signature.IsValid, signature.Error);
            Assert.True(signature.IsTrusted);
            Assert.Equal(PdfRevocationStatus.Good, signature.RevocationStatus);
        }
        else
        {
            // SignedCms does not read the certificates of the signature when one of them is malformed
            Assert.False(signature.IsValid);
            Assert.False(signature.IsTrusted is true);
        }

        var malformed = MakeExtensionUnreadable(pki.Responder.RawData);
        Assert.ThrowsAny<CryptographicException>(() => X509CertificateReader.Load(malformed));
        using var collector = new ValidationDataCollector(new PdfValidationDataOptions());
        Assert.Null(collector.AddCertificate(malformed));
        Assert.NotNull(collector.AddCertificate(pki.Responder.RawData));
    }

    [Fact]
    public async Task TheTimestampOfACertificateWithAnUnreadableExtensionIsNotValid()
    {
        using var certificate = CreateCertificate("rsa");
        using var authority = new TestTimestampAuthority(new DateTimeOffset(2026, 1, 2, 3, 4, 5, TimeSpan.Zero));
        using var httpClient = new HttpClient(authority);
        var signed = await PdfSigner.SignAsync(CreateDocument(), new PdfSignatureOptions(certificate) { TimestampAuthority = new Uri("http://timestamp.example.com/"), HttpClient = httpClient }, XunitCancellationToken);
        var timestamped = await PdfSigner.TimestampAsync(PdfDocument.Open(PdfSigner.Sign(CreateDocument(), new PdfSignatureOptions(certificate))), new PdfTimestampOptions(new Uri("http://timestamp.example.com/")) { HttpClient = httpClient }, XunitCancellationToken);
        foreach (var file in new[] { signed, timestamped })
        {
            var malformed = ReplaceCertificate(file, authority.Certificate.RawData);
            var signature = PdfSignatureVerifier.Verify(malformed, options: null, new PdfSignatureVerificationOptions())[^1];
            Assert.False(signature.IsValid);
            Assert.False(signature.IsTrusted);
            Assert.NotEmpty(await PdfSigner.AddValidationDataAsync(PdfDocument.Open(malformed), new PdfValidationDataOptions(), XunitCancellationToken));
        }
    }

    /// <summary>Makes the first extension of a certificate that a signature embeds unreadable.</summary>
    private static byte[] ReplaceCertificate(byte[] file, byte[] certificate)
    {
        var index = file.AsSpan().IndexOf(Encoding.ASCII.GetBytes(Convert.ToHexString(certificate)));
        Assert.True(index >= 0);
        var result = (byte[])file.Clone();
        Encoding.ASCII.GetBytes(Convert.ToHexString(MakeExtensionUnreadable(certificate))).CopyTo(result, index);
        return result;
    }

    /// <summary>
    /// Makes the last byte of the object identifier of the first extension of a certificate say that another byte follows: macOS
    /// and OpenSSL do not read the certificate, and Windows reads an extension without identifier, which .NET refuses.
    /// </summary>
    private static byte[] MakeExtensionUnreadable(byte[] certificate)
    {
        var result = (byte[])certificate.Clone();
        var index = result.AsSpan().IndexOf((ReadOnlySpan<byte>)[0x06, 0x03, 0x55, 0x1D]);
        Assert.True(index >= 0);
        result[index + 4] |= 0x80;
        return result;
    }

    [Fact]
    public void TheTimeOfTheOnlineChecksIsShared()
    {
        var clock = new ManualTimeProvider();
        var budget = new OnlineTimeBudget(TimeSpan.FromMinutes(1), clock);
        Assert.Equal(TimeSpan.FromSeconds(15), budget.GetRetrievalTimeout(0));
        Assert.Equal(TimeSpan.FromSeconds(15), budget.GetRetrievalTimeout(4));
        Assert.Equal(TimeSpan.FromSeconds(3), budget.GetRetrievalTimeout(20));
        Assert.Null(budget.GetRetrievalTimeout(100_000));

        // The time between the checks does not count
        clock.Timestamp += 3600;
        Assert.Equal(1, budget.Run(() => { clock.Timestamp += 40; return 1; }));
        Assert.Equal(TimeSpan.FromSeconds(5), budget.GetRetrievalTimeout(1));
        Assert.Throws<InvalidOperationException>(() => budget.Run<int>(() => { clock.Timestamp += 20; throw new InvalidOperationException(); }));
        Assert.Null(budget.GetRetrievalTimeout(1));

        Assert.Equal(TimeSpan.FromSeconds(15), new OnlineTimeBudget(Timeout.InfiniteTimeSpan, clock).GetRetrievalTimeout(1000));
        Assert.Equal(TimeSpan.FromMinutes(1), new PdfSignatureVerificationOptions().OnlineTimeout);
        Assert.Throws<ArgumentOutOfRangeException>(() => new PdfSignatureVerificationOptions { OnlineTimeout = TimeSpan.Zero });
    }

    [Fact]
    public void TheAddressesOfACertificateAreCounted()
    {
        using var pki = new TestCertificateAuthority();
        Assert.Equal(0, SignatureTrustEvaluator.CountAddresses(pki.Root));
        Assert.Equal(1, SignatureTrustEvaluator.CountAddresses(pki.Intermediate));
        using var signer = pki.CreateSigner("CN=Signer", 5, ["http://a.example/", "ldap://b.example/"], ["ldap:///c", "http://d.example/", "http://e.example/"]);
        Assert.Equal(6, SignatureTrustEvaluator.CountAddresses(signer));
    }

    [Fact]
    public void TheVerificationCanBeCanceled()
    {
        using var pki = new TestCertificateAuthority();
        var signed = PdfSigner.Sign(CreateDocument(), new PdfSignatureOptions(pki.Signer));
        var options = new PdfSignatureVerificationOptions();
        Assert.Single(PdfSignatureVerifier.Verify(signed, options: null, options, XunitCancellationToken));
        Assert.Throws<OperationCanceledException>(() => PdfSignatureVerifier.Verify(signed, options: null, options, new CancellationToken(canceled: true)));
    }

    [Fact]
    public void TheDuplicatesOfTheValidationDataAreReadOnce()
    {
        const int Copies = 20;
        using var pki = new TestCertificateAuthority { HasWrongOcspSignature = true };
        var wrongResponse = pki.CreateOcspResponse(pki.Signer);
        pki.HasWrongOcspSignature = false;
        var response = pki.CreateOcspResponse(pki.Signer);
        var signatureOptions = new PdfSignatureOptions(pki.Signer);
        signatureOptions.Certificates.Add(pki.Intermediate);
        var document = PdfDocument.Open(PdfSigner.Sign(CreateDocument(), signatureOptions));
        document.Catalog[PdfName.Create("DSS")] = new PdfDictionary
        {
            [PdfName.Create("Certs")] = CreateArray(pki.Responder.RawData),
            [PdfName.Create("CRLs")] = CreateArray(pki.RootCrl),
            [PdfName.Create("OCSPs")] = CreateArray(wrongResponse, response),
        };
        using var stream = new MemoryStream();
        document.SaveIncremental(stream);
        var file = stream.ToArray();

        var data = PdfSignatureVerifier.GetValidationData(file);
        Assert.Equal([pki.Responder.RawData], data.Certificates.Select(certificate => certificate.RawData));
        Assert.Equal([pki.RootCrl], data.CertificateRevocationLists);
        Assert.Equal([wrongResponse, response], data.OcspResponses);

        var options = new PdfSignatureVerificationOptions();
        options.TrustedRoots.Add(pki.Root);
        var signature = Assert.Single(PdfSignatureVerifier.Verify(file, options: null, options, XunitCancellationToken));
        Assert.True(signature.IsValid, signature.Error);
        Assert.True(signature.IsTrusted);
        Assert.Equal(PdfRevocationStatus.Good, signature.RevocationStatus);

        // Both responses, the certificate of the responder, and the list of the root
        foreach (var certificate in new[] { pki.Responder, pki.Intermediate })
        {
            data.Certificates.Add(certificate);
            data.Certificates.Add(certificate);
        }

        data.OcspResponses.Add(wrongResponse);
        using var evaluator = new SignatureTrustEvaluator(options, data);
        evaluator.Evaluate(signature, XunitCancellationToken);
        evaluator.Evaluate(signature, XunitCancellationToken);
        Assert.Equal(PdfRevocationStatus.Good, signature.RevocationStatus);
        Assert.Equal(4, evaluator.SignatureCheckCount);

        // The same streams many times, and other streams with the same data
        PdfArray CreateArray(params byte[][] values)
        {
            var array = new PdfArray();
            foreach (var value in values)
            {
                for (var i = 0; i < 2; i++)
                {
                    var reference = document.Objects.Add(new PdfStream([], value));
                    for (var j = 0; j < Copies; j++)
                    {
                        array.Add(reference);
                    }
                }
            }

            return array;
        }
    }

    [Theory]
    [InlineData(100, 40, PdfRevocationStatus.Good)]
    [InlineData(41, 40, PdfRevocationStatus.Unknown)] // The last response is good, and is not checked
    public void TheSignaturesOfTheRevocationDataThatAreCheckedAreLimited(int maxChecks, int wrongChecks, PdfRevocationStatus expected)
    {
        const int ResponderCount = 5;
        using var pki = new TestCertificateAuthority { HasWrongOcspSignature = true };
        var now = DateTimeOffset.UtcNow;
        var responses = new List<OcspResponseData>();
        for (var i = 0; i < wrongChecks / ResponderCount; i++)
        {
            pki.OcspTime = now.AddMinutes(-i);
            responses.Add(OcspResponseData.TryRead(pki.CreateOcspResponse(pki.Signer))!);
        }

        pki.HasWrongOcspSignature = false;
        responses.Add(OcspResponseData.TryRead(pki.CreateOcspResponse(pki.Signer))!);
        var responders = Enumerable.Range(0, ResponderCount).Select(i => pki.CreateResponder((byte)(10 + i))).ToList();
        using var evaluator = new SignatureTrustEvaluator(new PdfSignatureVerificationOptions(), new PdfValidationData(), maxChecks);
        var evidence = new SignatureTrustEvaluator.Evidence(responders, [], responses);
        Assert.Equal(expected, evaluator.GetRevocationStatus(pki.Signer, pki.Intermediate, now, evidence, XunitCancellationToken).Status);

        // Each response with each responder, then the certificate of the responder of the last one
        Assert.Equal(Math.Min(maxChecks, wrongChecks + 2), evaluator.SignatureCheckCount);
        Assert.Throws<OperationCanceledException>(() => evaluator.GetRevocationStatus(pki.Signer, pki.Intermediate, now, evidence, new CancellationToken(canceled: true)));
        foreach (var responder in responders)
        {
            responder.Dispose();
        }
    }

    /// <summary>A clock whose timestamps are seconds.</summary>
    private sealed class ManualTimeProvider : TimeProvider
    {
        public long Timestamp { get; set; }

        public override long TimestampFrequency => 1;

        public override long GetTimestamp() => Timestamp;
    }

    [Fact]
    public async Task AResponderWithAMalformedUsageIsNotAuthorized()
    {
        // The extended key usage of the responder is an OCTET STRING: .NET throws when it decodes it
        using var pki = new TestCertificateAuthority(hasMalformedResponderUsage: true);

        // The revocation list, which is downloaded after the response, is too old to give the status
        pki.IntermediateCrl = pki.CreateIntermediateCrl(DateTimeOffset.UtcNow.AddDays(-2), DateTimeOffset.UtcNow.AddDays(-1));
        using var httpClient = new HttpClient(pki, disposeHandler: false);
        var signed = PdfSigner.Sign(CreateDocument(), new PdfSignatureOptions(pki.Signer));
        var validationDataOptions = new PdfValidationDataOptions { DownloadMissingData = true, HttpClient = httpClient };
        validationDataOptions.Certificates.Add(pki.Root);
        var file = await PdfSigner.AddValidationDataAsync(PdfDocument.Open(signed), validationDataOptions, XunitCancellationToken);
        Assert.Single(PdfSignatureVerifier.GetValidationData(file).OcspResponses);

        var verificationOptions = new PdfSignatureVerificationOptions();
        verificationOptions.TrustedRoots.Add(pki.Root);
        var signature = PdfSignatureVerifier.Verify(file, options: null, verificationOptions).Single();
        Assert.True(signature.IsValid, signature.Error);
        Assert.Equal(PdfRevocationStatus.Unknown, signature.RevocationStatus);
        Assert.True(signature.IsTrusted);
    }

    [Fact]
    public async Task PadesLevelsAreDetected()
    {
        using var pki = new TestCertificateAuthority();
        using var authority = new TestTimestampAuthority(DateTimeOffset.UtcNow);
        using var timestampClient = new HttpClient(authority);
        using var pkiClient = new HttpClient(pki, disposeHandler: false);
        var timestampUri = new Uri("http://timestamp.example.com/");

        var baselineB = PdfSigner.Sign(CreateDocument(), new PdfSignatureOptions(pki.Signer));
        Assert.Equal(PdfSignatureLevel.BaselineB, PdfSignatureVerifier.Verify(baselineB).Single().Level);

        var baselineT = await PdfSigner.SignAsync(CreateDocument(), new PdfSignatureOptions(pki.Signer) { TimestampAuthority = timestampUri, HttpClient = timestampClient }, XunitCancellationToken);
        Assert.Equal(PdfSignatureLevel.BaselineT, PdfSignatureVerifier.Verify(baselineT).Single().Level);

        // The validation data of a store without the revocation evidence of the chain is not B-LT
        var incomplete = new PdfValidationData();
        incomplete.Certificates.Add(pki.Intermediate);
        incomplete.Certificates.Add(pki.Root);
        Assert.Equal(PdfSignatureLevel.BaselineT, PdfSignatureVerifier.Verify(PdfSigner.AddValidationData(PdfDocument.Open(baselineT), incomplete)).Single().Level);

        var validationDataOptions = new PdfValidationDataOptions { DownloadMissingData = true, HttpClient = pkiClient };
        validationDataOptions.Certificates.Add(pki.Root);
        var baselineLT = await PdfSigner.AddValidationDataAsync(PdfDocument.Open(baselineT), validationDataOptions, XunitCancellationToken);
        Assert.Equal(PdfSignatureLevel.BaselineLT, PdfSignatureVerifier.Verify(baselineLT).Single().Level);

        var baselineLTA = await PdfSigner.TimestampAsync(PdfDocument.Open(baselineLT), new PdfTimestampOptions(timestampUri) { HttpClient = timestampClient }, XunitCancellationToken);
        Assert.Equal([PdfSignatureLevel.BaselineLTA, PdfSignatureLevel.None], PdfSignatureVerifier.Verify(baselineLTA).Select(signature => signature.Level));

        // A document time stamp after a B-B signature makes it B-T
        var stamped = await PdfSigner.TimestampAsync(PdfDocument.Open(baselineB), new PdfTimestampOptions(timestampUri) { HttpClient = timestampClient }, XunitCancellationToken);
        Assert.Equal([PdfSignatureLevel.BaselineT, PdfSignatureLevel.None], PdfSignatureVerifier.Verify(stamped).Select(signature => signature.Level));

        // Another format, or a signature that is not valid, is not PAdES
        var pkcs7 = Encoding.Latin1.GetBytes(Encoding.Latin1.GetString(baselineB).Replace("/ETSI.CAdES.detached", "/adbe.pkcs7.detached", StringComparison.Ordinal));
        pkcs7 = ReplaceSignature(pkcs7, content => SignWithAttributes(content, pki.Signer, includeSigningTime: true));
        var signature = PdfSignatureVerifier.Verify(pkcs7).Single();
        Assert.True(signature.IsValid, signature.Error);
        Assert.Equal(PdfSignatureLevel.None, signature.Level);
        var tampered = (byte[])baselineB.Clone();
        tampered[Encoding.Latin1.GetString(tampered).IndexOf("%%EOF", StringComparison.Ordinal) + 1] = (byte)'X';
        Assert.Equal(PdfSignatureLevel.None, PdfSignatureVerifier.Verify(tampered).Single().Level);
    }

    [Fact]
    public async Task TheValidationDataIsDecodedOncePerRevision()
    {
        // Signatures with the usual cycle: the signature, its validation data, a document time stamp
        using var pki = new TestCertificateAuthority();
        using var authority = new TestTimestampAuthority(DateTimeOffset.UtcNow);
        using var timestampClient = new HttpClient(authority);
        var timestampOptions = new PdfTimestampOptions(new Uri("http://timestamp.example.com/")) { HttpClient = timestampClient };
        var largeCrl = new byte[4 * 1024 * 1024];
        CertificateRevocationList.CopyTo(largeCrl, 0);
        var validationOptions = new PdfValidationDataOptions();
        validationOptions.Certificates.Add(pki.Root);
        validationOptions.Certificates.Add(pki.Intermediate);
        validationOptions.CertificateRevocationLists.Add(pki.IntermediateCrl);
        validationOptions.CertificateRevocationLists.Add(pki.RootCrl);
        validationOptions.CertificateRevocationLists.Add(largeCrl);
        var file = CreateDocument().ToByteArray();
        const int Count = 6;
        for (var i = 0; i < Count; i++)
        {
            file = PdfSigner.Sign(PdfDocument.Open(file), new PdfSignatureOptions(pki.Signer));
            file = PdfSigner.AddValidationData(PdfDocument.Open(file), validationOptions);
            file = await PdfSigner.TimestampAsync(PdfDocument.Open(file), timestampOptions, XunitCancellationToken);
        }

        var before = GC.GetAllocatedBytesForCurrentThread();
        var signatures = PdfSignatureVerifier.Verify(file);
        var allocated = GC.GetAllocatedBytesForCurrentThread() - before;

        Assert.Equal(Enumerable.Repeat(PdfSignatureLevel.BaselineLTA, Count), signatures.Where(signature => !signature.IsDocumentTimestamp).Select(signature => signature.Level));
        Assert.True(allocated < 4L * largeCrl.Length, $"{allocated} bytes are allocated for a revocation list of {largeCrl.Length} bytes");
    }

    [Fact]
    public void WeakAlgorithmsAreReported()
    {
        using var weakKey = RSA.Create(1024);
        var now = DateTimeOffset.UtcNow;
        using var weakCertificate = new CertificateRequest("CN=Weak signer", weakKey, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1).CreateSelfSigned(now.AddDays(-1), now.AddYears(1));
        var signature = PdfSignatureVerifier.Verify(PdfSigner.Sign(CreateDocument(), new PdfSignatureOptions(weakCertificate))).Single();
        Assert.True(signature.IsValid, signature.Error);
        Assert.True(signature.HasWeakAlgorithms);
        Assert.Equal(["RSA key of 1024 bits"], signature.WeakAlgorithms);

        using var certificate = CreateCertificate("rsa");
        using var ecdsa = CreateCertificate("ecdsa");
        var signed = PdfSigner.Sign(CreateDocument(), new PdfSignatureOptions(certificate));
        Assert.False(PdfSignatureVerifier.Verify(signed).Single().HasWeakAlgorithms);
        Assert.Empty(PdfSignatureVerifier.Verify(PdfSigner.Sign(CreateDocument(), new PdfSignatureOptions(ecdsa))).Single().WeakAlgorithms);

        // A SHA-1 digest of the signed bytes
        var pkcs7 = Encoding.Latin1.GetBytes(Encoding.Latin1.GetString(signed).Replace("/ETSI.CAdES.detached", "/adbe.pkcs7.detached", StringComparison.Ordinal));
        var sha1 = ReplaceSignature(pkcs7, content =>
        {
            var cms = new SignedCms(new ContentInfo(content), detached: true);
            cms.ComputeSignature(new CmsSigner(certificate) { DigestAlgorithm = new Oid("1.3.14.3.2.26") }, silent: true);
            return cms.Encode();
        });
        signature = PdfSignatureVerifier.Verify(sha1).Single();
        Assert.True(signature.IsValid, signature.Error);
        Assert.Contains("SHA-1 digest", signature.WeakAlgorithms);
    }

    [Theory]
    [InlineData("1.3.14.3.2.26", "SHA-1 signature of a time stamp")]
    [InlineData("2.16.840.1.101.3.4.2.1", null)]
    public async Task TheAlgorithmsOfTheSignatureOfATimestampAreReported(string digestAlgorithm, string? expected)
    {
        using var certificate = CreateCertificate("rsa");
        using var authority = new TestTimestampAuthority(DateTimeOffset.UtcNow) { SignatureDigestAlgorithm = digestAlgorithm };
        using var client = new HttpClient(authority);

        var signed = await PdfSigner.SignAsync(CreateDocument(), new PdfSignatureOptions(certificate) { TimestampAuthority = new Uri("http://timestamp.example.com/"), HttpClient = client }, XunitCancellationToken);

        var signature = PdfSignatureVerifier.Verify(signed).Single();
        Assert.True(signature.IsTimestampValid, signature.Error);
        Assert.Equal(expected is null ? [] : [expected], signature.WeakAlgorithms);
    }

    /// <summary>The <c>adbe-revocationInfoArchival</c> attribute: a SEQUENCE of <c>crl [0] EXPLICIT SEQUENCE OF CertificateList</c>.</summary>
    private static byte[] EncodeRevocationInfoArchival(params byte[][] crls)
    {
        var writer = new AsnWriter(AsnEncodingRules.DER);
        using (writer.PushSequence())
        using (writer.PushSequence(new Asn1Tag(TagClass.ContextSpecific, 0, isConstructed: true)))
        using (writer.PushSequence())
        {
            foreach (var crl in crls)
            {
                writer.WriteEncodedValue(crl);
            }
        }

        return writer.Encode();
    }

    [System.Diagnostics.CodeAnalysis.SuppressMessage("Security", "CA5350:Do Not Use Weak Cryptographic Algorithms", Justification = "OCSP certificate identifiers and VRI keys use SHA-1")]
    private static byte[] Sha1(byte[] data) => SHA1.HashData(data);

    [System.Diagnostics.CodeAnalysis.SuppressMessage("Security", "CA5350:Do Not Use Weak Cryptographic Algorithms", Justification = "VRI keys use SHA-1")]
    private static byte[] Sha1(ReadOnlySpan<byte> data) => SHA1.HashData(data);

    private static readonly byte[] CertificateRevocationList = CreateCertificateRevocationList();

    private static byte[] CreateCertificateRevocationList()
    {
        using var key = RSA.Create(2048);
        var now = DateTimeOffset.UtcNow;
        var request = new CertificateRequest("CN=CRL issuer", key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        request.CertificateExtensions.Add(new X509BasicConstraintsExtension(certificateAuthority: true, hasPathLengthConstraint: false, 0, critical: true));
        request.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.CrlSign | X509KeyUsageFlags.KeyCertSign, critical: true));
        request.CertificateExtensions.Add(new X509SubjectKeyIdentifierExtension(request.PublicKey, critical: false));
        using var issuer = request.CreateSelfSigned(now.AddDays(-1), now.AddYears(1));
        return new CertificateRevocationListBuilder().Build(issuer, 1, now.AddDays(7), HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1, now);
    }

    private static PdfDocument CreateDocumentWithTextField()
    {
        var document = CreateDocument();
        var field = document.Objects.Add(new PdfDictionary { [PdfName.Create("FT")] = PdfName.Create("Tx"), [PdfName.Create("T")] = PdfString.FromText("Name") });
        document.Catalog[PdfNames.AcroForm] = document.Objects.Add(new PdfDictionary { [PdfName.Create("Fields")] = new PdfArray(field) });
        return document;
    }

    /// <summary>A text field "Name", and a field "Group" whose kid "Item" is a field merged with its widget on the page.</summary>
    private static PdfDocument CreateDocumentWithGroup()
    {
        var document = CreateDocumentWithTextField();
        var page = document.Pages[0];
        var group = document.Objects.Add(new PdfDictionary { [PdfName.Create("FT")] = PdfName.Create("Tx"), [PdfName.Create("T")] = PdfString.FromText("Group") });
        var item = document.Objects.Add(new PdfDictionary
        {
            [PdfNames.Type] = PdfNames.Annot,
            [PdfNames.Subtype] = PdfName.Create("Widget"),
            [PdfName.Create("T")] = PdfString.FromText("Item"),
            [PdfNames.Parent] = group,
            [PdfNames.Rect] = PdfArray.FromNumbers(10, 10, 100, 30),
            [PdfNames.P] = page.Reference,
        });
        ((PdfDictionary)group.Resolve())[PdfNames.Kids] = new PdfArray(item);
        page.Dictionary[PdfNames.Annots] = new PdfArray(item);
        document.Catalog.Get<PdfDictionary>(PdfNames.AcroForm)!.Get<PdfArray>(PdfName.Create("Fields"))!.Add(group);
        return document;
    }

    private static void AddFields(PdfDocument document, params PdfReference[] references)
    {
        var fields = document.Catalog.Get<PdfDictionary>(PdfNames.AcroForm)!.Get<PdfArray>(PdfName.Create("Fields"))!;
        foreach (var reference in references)
        {
            fields.Add(reference);
        }
    }

    private static PdfDictionary GetField(PdfDocument document, string name)
    {
        foreach (var item in document.Catalog.Get<PdfDictionary>(PdfNames.AcroForm)!.Get<PdfArray>(PdfName.Create("Fields"))!)
        {
            if (PdfReference.ResolveIfReference(item) is PdfDictionary field && field.GetText(PdfName.Create("T")) == name)
                return field;
        }

        throw new InvalidOperationException("No field " + name);
    }

    private static byte[] SaveIncremental(PdfDocument document)
    {
        using var stream = new MemoryStream();
        document.SaveIncremental(stream);
        return stream.ToArray();
    }

    /// <summary>Replaces the CMS signature of a signed file by another one of the same signed bytes, built by the test.</summary>
    private static byte[] ReplaceSignature(byte[] signed, Func<byte[], byte[]> sign)
    {
        var ranges = PdfSignatureVerifier.Verify(signed).Single().ByteRanges;
        var content = signed.AsSpan(0, (int)ranges[0].Length).ToArray().Concat(signed.AsSpan((int)ranges[1].Offset).ToArray()).ToArray();
        var hex = Encoding.ASCII.GetBytes(Convert.ToHexString(sign(content)));
        var gap = (int)(ranges[1].Offset - ranges[0].Length) - 2;
        Assert.True(hex.Length - gap <= 0, "The signature does not fit");
        var result = (byte[])signed.Clone();
        result.AsSpan((int)ranges[0].Length + 1, gap).Fill((byte)'0');
        hex.CopyTo(result, (int)ranges[0].Length + 1);
        return result;
    }

    private static SignedCms DecodeWithContent(byte[] signed, PdfSignatureInfo signature)
    {
        var ranges = signature.ByteRanges;
        var content = signed.AsSpan(0, (int)ranges[0].Length).ToArray().Concat(signed.AsSpan((int)ranges[1].Offset).ToArray()).ToArray();
        var contents = Convert.FromHexString(Encoding.ASCII.GetString(signed, (int)ranges[0].Length + 1, (int)(ranges[1].Offset - ranges[0].Length) - 2));
        var cms = new SignedCms(new ContentInfo(content), detached: true);
        cms.Decode(contents.AsSpan(0, GetEncodedLength(contents)));
        return cms;
    }

    private static byte[] SignWithAttributes(byte[] content, X509Certificate2 certificate, bool includeSigningTime)
    {
        var cms = new SignedCms(new ContentInfo(content), detached: true);
        var signer = new CmsSigner(certificate) { DigestAlgorithm = new Oid("2.16.840.1.101.3.4.2.1") };
        if (includeSigningTime)
        {
            signer.SignedAttributes.Add(new Pkcs9SigningTime(new DateTime(2026, 1, 2, 3, 4, 5, DateTimeKind.Utc)));
        }

        cms.ComputeSignature(signer, silent: true);
        return cms.Encode();
    }

    private static async Task<byte[]> RequestTokenAsync(HttpClient httpClient, byte[] hash)
    {
        var request = Rfc3161TimestampRequest.CreateFromHash(hash, HashAlgorithmName.SHA256, requestSignerCertificates: true);
        using var content = new ByteArrayContent(request.Encode());
        using var response = await httpClient.PostAsync(new Uri("http://timestamp.example.com/"), content, XunitCancellationToken);
        return request.ProcessResponse(await response.Content.ReadAsByteArrayAsync(XunitCancellationToken), out _).AsSignedCms().Encode();
    }

    /// <summary>The ESS signing-certificate-v2 attribute of RFC 5035, with the issuer and the serial number.</summary>
    private static byte[] EncodeSigningCertificateV2(X509Certificate2 certificate)
    {
        var writer = new AsnWriter(AsnEncodingRules.DER);
        using (writer.PushSequence())
        using (writer.PushSequence())
        using (writer.PushSequence())
        {
            writer.WriteOctetString(SHA256.HashData(certificate.RawData));
            using (writer.PushSequence())
            {
                using (writer.PushSequence())
                using (writer.PushSequence(new Asn1Tag(TagClass.ContextSpecific, 4, isConstructed: true)))
                {
                    writer.WriteEncodedValue(certificate.IssuerName.RawData);
                }

                writer.WriteInteger(certificate.SerialNumberBytes.Span);
            }
        }

        return writer.Encode();
    }

    private static PdfDocument CreateDocument()
    {
        var document = new PdfDocument();
        document.Pages.Add(PdfSize.A4).CreateContentBuilder().DrawText("Signed", PdfFont.GetStandardFont(PdfStandardFont.Helvetica), 24, 60, 700);
        return document;
    }

    private static X509Certificate2 CreateCertificate(string key)
    {
        var now = DateTimeOffset.UtcNow;
        if (key == "ecdsa")
        {
            using var ecdsa = ECDsa.Create(ECCurve.NamedCurves.nistP256);
            return new CertificateRequest("CN=ECDSA signer", ecdsa, HashAlgorithmName.SHA256).CreateSelfSigned(now.AddDays(-1), now.AddYears(1));
        }

        using var rsa = RSA.Create(2048);
        var request = new CertificateRequest("CN=RSA signer, O=Meziantou", rsa, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        request.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.DigitalSignature | X509KeyUsageFlags.NonRepudiation, critical: true));
        return request.CreateSelfSigned(now.AddDays(-1), now.AddYears(1));
    }

    private static PdfDictionary GetSignatureDictionary(byte[] file) => GetSignatureDictionary(PdfDocument.Open(file));

    private static PdfDictionary GetSignatureDictionary(PdfDocument document)
    {
        var field = (PdfDictionary)document.Catalog.Get<PdfDictionary>(PdfNames.AcroForm)!.Get<PdfArray>(PdfName.Create("Fields"))!.GetResolved(0)!;
        return field.Get<PdfDictionary>(PdfName.Create("V"))!;
    }

    private static int GetEncodedLength(ReadOnlySpan<byte> data)
    {
        AsnDecoder.ReadEncodedValue(data, AsnEncodingRules.BER, out _, out _, out var length);
        return length;
    }

    [Fact]
    public void Example_IsSignedByTrustedSigner()
    {
        using var certificate = CreateCertificate("ecdsa");
        using var other = CreateCertificate("ecdsa");
        var signed = PdfSigner.Sign(CreateDocument(), new PdfSignatureOptions(certificate));

        Assert.True(IsSignedByTrustedSigner(signed, certificate));
        Assert.False(IsSignedByTrustedSigner(signed, other));

        // A change appended after the signature: the signature no longer covers the whole file
        var document = PdfDocument.Open(signed);
        document.Information.Title = "Changed";
        using var changed = new MemoryStream();
        document.SaveIncremental(changed);
        Assert.False(IsSignedByTrustedSigner(changed.ToArray(), certificate));
    }

    #region PdfSigning_Verify
    public static bool IsSignedByTrustedSigner(byte[] file, X509Certificate2 trustedRoot)
    {
        foreach (var signature in PdfSignatureVerifier.Verify(file))
        {
            // A document time stamp proves a date, not the agreement of a person
            if (signature.IsDocumentTimestamp)
                continue;

            // Intact and cryptographically valid, and nothing was appended to the file after it
            if (!signature.IsValid || !signature.CoversWholeDocument || signature.Certificate is null)
                continue;

            // The library does not decide whether the signer is trusted: the application builds the chain
            using var chain = new X509Chain();
            chain.ChainPolicy.TrustMode = X509ChainTrustMode.CustomRootTrust;
            chain.ChainPolicy.CustomTrustStore.Add(trustedRoot);
            chain.ChainPolicy.ExtraStore.AddRange(signature.Certificates);
            chain.ChainPolicy.RevocationMode = X509RevocationMode.NoCheck; // a private root without revocation lists
            if (chain.Build(signature.Certificate))
                return true;
        }

        return false;
    }
    #endregion

    [Fact]
    public void TheContentOfAPageIsNeverPartOfAnAnnotation()
    {
        using var certificate = CreateCertificate("rsa");

        // A link of the first page goes to the second page
        var document = CreateTwoPages();
        document.Pages[0].Annotations.AddLink(new PdfRectangle(0, 0, 10, 10), PdfDestination.Fit(document.Pages[1]));
        var certified = PdfSigner.Sign(document, new PdfSignatureOptions(certificate) { Certification = PdfCertificationLevel.FormFillingAndAnnotations });
        var changed = PdfDocument.Open(certified);
        GetContent(changed).SetData("1 0 0 rg 0 0 50 50 re f"u8);
        AssertIsForbidden(SaveIncremental(changed));

        // A new annotation uses the content of the page as its appearance, and changes it
        changed = PdfDocument.Open(certified);
        var annotation = changed.Pages[0].Annotations.AddLink(new PdfRectangle(20, 20, 30, 30), new Uri("https://example.com/"));
        annotation.Dictionary[PdfName.Create("AP")] = new PdfDictionary { [PdfNames.N] = changed.Pages[1].Dictionary[PdfNames.Contents]! };
        GetContent(changed).SetData("1 0 0 rg 0 0 50 50 re f"u8);
        AssertIsForbidden(SaveIncremental(changed));

        // The same for an object that is not part of a page
        changed = PdfDocument.Open(certified);
        annotation = changed.Pages[0].Annotations.AddLink(new PdfRectangle(20, 20, 30, 30), new Uri("https://example.com/"));
        annotation.Dictionary[PdfName.Create("Other")] = changed.Catalog[PdfName.Create("Custom")]!;
        changed.Catalog.Get<PdfDictionary>(PdfName.Create("Custom"))![PdfName.Create("Value")] = PdfInteger.Get(2);
        AssertIsForbidden(SaveIncremental(changed));
    }

    [Theory]
    [InlineData("null")]
    [InlineData("<< /Type /XRef /Length 0 >>\nstream\n\nendstream")]
    [InlineData("<< /Type /ObjStm /N 0 /First 0 /Length 0 >>\nstream\n\nendstream")]
    public void AnObjectReplacedByAnotherKindOfObjectIsReported(string replacement)
    {
        using var certificate = CreateCertificate("rsa");
        var certified = PdfSigner.Sign(CreateTwoPages(), new PdfSignatureOptions(certificate) { Certification = PdfCertificationLevel.FormFillingAndAnnotations });
        var document = PdfDocument.Open(certified);
        var content = (PdfReference)document.Pages[1].Dictionary[PdfNames.Contents]!;
        var root = (PdfReference)document.Trailer[PdfNames.Root]!;

        var changed = HandWrittenPdf.AppendUpdate(certified, [(content.ObjectNumber, replacement)], $"<< /Size 1000 /Root {root.ObjectNumber} 0 R /Prev {{prev}} >>");

        AssertIsForbidden(changed);
        Assert.Contains(content.ObjectNumber, PdfSignatureVerifier.Verify(changed).Single().Modifications.Select(modification => modification.ObjectNumber));
    }

    [Fact]
    public void TheObjectsOfAChangedObjectStreamAreCompared()
    {
        using var certificate = CreateCertificate("rsa");
        var original = new HandWrittenPdf { UseXrefStream = true }
            .Add(1, "<< /Type /Catalog /Pages 2 0 R /Custom 4 0 R >>")
            .Add(2, "<< /Type /Pages /Kids [3 0 R] /Count 1 >>")
            .Add(3, "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 100 100] >>")
            .Add(4, "(original)")
            .Add(5, "(same)")
            .Compress(4, 5);
        var certified = PdfSigner.Sign(PdfDocument.Open(original.ToArray()), new PdfSignatureOptions(certificate) { Certification = PdfCertificationLevel.FormFillingAndAnnotations });
        var document = PdfDocument.Open(certified);
        var root = (PdfReference)document.Trailer[PdfNames.Root]!;
        var entry = document.Objects.GetEntry(4)!;
        Assert.True(entry.ContainerNumber > 0);

        // The update only has the object stream: the entries of its objects do not change
        const string Data = "4 0 5 11 (replaced) (same)";
        var changed = HandWrittenPdf.AppendUpdate(certified, [(entry.ContainerNumber, HandWrittenPdf.Stream(Data, " /Type /ObjStm /N 2 /First 9"))], $"<< /Size 1000 /Root {root.ObjectNumber} 0 R /Prev {{prev}} >>");
        Assert.Equal("replaced", ((PdfString)PdfDocument.Open(changed).Objects.GetReferences().Single(reference => reference.ObjectNumber == 4).Resolve()).ToText());

        AssertIsForbidden(changed);
        Assert.Equal([4], PdfSignatureVerifier.Verify(changed).Single().Modifications.Select(modification => modification.ObjectNumber));
    }

    [Theory]
    [InlineData("WrongEntry")]
    [InlineData("StreamLengthPastTheEnd")]
    [InlineData("StreamLengthToTheEndOfTheRevision")]
    [InlineData("WrongObjectStreamEntry")]
    [InlineData("ObjectMissingFromItsObjectStream")]
    public void AnObjectThatAnUpdateShadowsIsAModification(string attack)
    {
        // A signed revision whose object is not where its cross-reference entry says (another signer kept the entry): the
        // update appends bytes that change the object, without an entry for it
        using var certificate = CreateCertificate("rsa");
        var (original, shadowed, objectNumber, append) = CreateShadowAttack(attack, certificate);
        var certified = CertifyThenReplaceOriginal(original, shadowed, certificate);
        Assert.True(PdfSignatureVerifier.Verify(certified).Single().IsValid);

        var attacked = append(certified);
        var signedValue = PdfDocument.Open(certified).Objects.GetReferences().Single(reference => reference.ObjectNumber == objectNumber).Resolve();
        var attackedValue = PdfDocument.Open(attacked).Objects.GetReferences().Single(reference => reference.ObjectNumber == objectNumber).Resolve();
        Assert.NotEqual(GetBytes(signedValue), GetBytes(attackedValue));

        AssertIsForbidden(attacked);
        Assert.Contains(objectNumber, PdfSignatureVerifier.Verify(attacked).Single().Modifications.Select(modification => modification.ObjectNumber));

        static byte[] GetBytes(PdfObject value) => value is PdfStream stream ? stream.GetDecodedData() : Encoding.Latin1.GetBytes(value.ToString()!);
    }

    [Theory]
    [InlineData("WrongEntry")]
    [InlineData("StreamLengthPastTheEnd")]
    [InlineData("StreamLengthToTheEndOfTheRevision")]
    [InlineData("WrongObjectStreamEntry")]
    [InlineData("ObjectMissingFromItsObjectStream")]
    public void TheSignerRewritesAFileWhoseObjectsAppendedBytesCanChange(string attack)
    {
        using var certificate = CreateCertificate("rsa");
        var (_, shadowed, _, append) = CreateShadowAttack(attack, certificate);
        var certified = PdfSigner.Sign(PdfDocument.Open(shadowed), new PdfSignatureOptions(certificate) { Certification = PdfCertificationLevel.NoChanges });

        // The file is saved whole: every object is at its entry, and the bytes the attack appends do not change it
        var document = PdfDocument.Open(certified);
        foreach (var reference in document.Objects.GetReferences())
        {
            reference.Resolve();
        }

        Assert.False(document.Reader!.HasObjectsAffectedByAppendedBytes);
        Assert.Empty(document.Diagnostics);
        var signature = PdfSignatureVerifier.Verify(append(certified)).Single();
        Assert.True(signature.IsValid, signature.Error);
        Assert.Empty(signature.Modifications);
    }

    [Theory]
    [InlineData("Root")]
    [InlineData("ID")]
    [InlineData("Encrypt")]
    public void AnUpdateThatChangesTheTrailerIsAModification(string entry)
    {
        using var certificate = CreateCertificate("rsa");
        var (certified, attacked, options) = CreateTrailerAttack(entry, certificate);
        Assert.True(PdfSignatureVerifier.Verify(certified, options).Single().IsValid);

        var signature = PdfSignatureVerifier.Verify(attacked, options).Single();
        Assert.True(signature.IsDocumentIntact);
        Assert.False(signature.AreModificationsPermitted);
        Assert.Contains(signature.Modifications, modification => modification is { ObjectNumber: 0, Kind: PdfModificationKind.Other });
    }

    [Fact]
    public void AnUpdateThatKeepsTheTrailerIsNotAModificationOfTheTrailer()
    {
        // An update of the library changes the second part of the identifier only
        using var certificate = CreateCertificate("rsa");
        var certified = PdfSigner.Sign(CreateTwoPages(), new PdfSignatureOptions(certificate) { Certification = PdfCertificationLevel.FormFillingAndAnnotations });
        var document = PdfDocument.Open(certified);
        document.Pages[0].Annotations.AddLink(new PdfRectangle(20, 20, 30, 30), new Uri("https://example.com/"));
        var changed = SaveIncremental(document);
        Assert.NotEqual(GetTrailerEntry(certified, PdfNames.ID), GetTrailerEntry(changed, PdfNames.ID));

        var signature = PdfSignatureVerifier.Verify(changed).Single();
        Assert.True(signature.IsValid, signature.Error);
        Assert.DoesNotContain(signature.Modifications, modification => modification.ObjectNumber == 0);
    }

    [Fact]
    public void AnObjectReplacedByAnotherGenerationIsAModification()
    {
        // The update defines the object 5 with the generation 1: the references "5 0 R" of the signed revision resolve to
        // the null object, and the content of the page is removed
        using var certificate = CreateCertificate("rsa");
        var certified = PdfSigner.Sign(CreateTwoPages(), new PdfSignatureOptions(certificate) { Certification = PdfCertificationLevel.FormFillingAndAnnotations });
        var root = (PdfReference)PdfDocument.Open(certified).Trailer[PdfNames.Root]!;

        var changed = HandWrittenPdf.AppendUpdate(certified, [(5, "null")], $"<< /Size 1000 /Root {root.ObjectNumber} 0 R /Prev {{prev}} >>", generation: 1);
        Assert.Null(PdfDocument.Open(changed).Pages[1].Dictionary.Get<PdfStream>(PdfNames.Contents));

        AssertIsForbidden(changed);
        Assert.Contains(PdfSignatureVerifier.Verify(changed).Single().Modifications, modification => modification is { ObjectNumber: 5, Kind: PdfModificationKind.Other, IsNewObject: false });
    }

    /// <summary>
    /// Creates a certified file and an update that only changes its trailer: another catalog that the signed revision
    /// already has (unreferenced), another first part of the identifier, or another encryption dictionary with the same keys.
    /// </summary>
    private static (byte[] Certified, byte[] Attacked, PdfReadOptions? Options) CreateTrailerAttack(string entry, X509Certificate2 certificate)
    {
        var signatureOptions = new PdfSignatureOptions(certificate) { Certification = PdfCertificationLevel.NoChanges };
        switch (entry)
        {
            case "Root":
            {
                // The object 50 is a catalog whose page tree is another one: it must reference the form and the
                // certification the signature adds, whose numbers are found by signing the file once
                var first = PdfSigner.Sign(PdfDocument.Open(CreateFile("<< >>")), signatureOptions);
                var catalog = PdfDocument.Open(first).Catalog;
                var form = (PdfReference)catalog[PdfNames.AcroForm]!;
                var docMdp = (PdfReference)catalog.Get<PdfDictionary>(PdfName.Create("Perms"))![PdfName.Create("DocMDP")]!;
                var certified = PdfSigner.Sign(PdfDocument.Open(CreateFile(string.Create(CultureInfo.InvariantCulture, $"<< /Type /Catalog /Pages 7 0 R /AcroForm {form.ObjectNumber} 0 R /Perms << /DocMDP {docMdp.ObjectNumber} 0 R >> >>"))), signatureOptions);
                Assert.Equal(form.ObjectNumber, ((PdfReference)PdfDocument.Open(certified).Catalog[PdfNames.AcroForm]!).ObjectNumber);

                var attacked = HandWrittenPdf.AppendUpdate(certified, [], $"<< /Size 1000 /Root 50 0 R /Prev {{prev}} /ID {GetTrailerEntry(certified, PdfNames.ID)} >>");
                Assert.Null(PdfDocument.Open(certified).Pages[0].Dictionary[PdfNames.Contents]);
                Assert.NotNull(PdfDocument.Open(attacked).Pages[0].Dictionary[PdfNames.Contents]);
                return (certified, attacked, null);
            }

            case "ID":
            {
                var certified = PdfSigner.Sign(CreateTwoPages(), signatureOptions);
                var attacked = HandWrittenPdf.AppendUpdate(certified, [], $"<< /Size 1000 /Root 1 0 R /Prev {{prev}} /ID [<00112233445566778899AABBCCDDEEFF> <00112233445566778899AABBCCDDEEFF>] >>");
                return (certified, attacked, null);
            }

            case "Encrypt":
            {
                // The update gives a copy of the encryption dictionary: the keys are the same, the encryption is another object
                var options = new PdfReadOptions { Password = "user" };
                var document = CreateTwoPages();
                document.Encryption = new PdfEncryption("user", "owner") { Algorithm = PdfEncryptionAlgorithm.AesWith128BitKey };
                var certified = PdfSigner.Sign(PdfDocument.Open(document.ToByteArray(), options), signatureOptions);
                var encrypt = Serialize(PdfReference.ResolveIfReference(PdfDocument.Open(certified, options).Trailer[PdfNames.Encrypt]!));
                var attacked = HandWrittenPdf.AppendUpdate(certified, [], $"<< /Size 1000 /Root 1 0 R /Prev {{prev}} /ID {GetTrailerEntry(certified, PdfNames.ID, options)} /Encrypt {encrypt} >>");
                Assert.Equal(GetContent(PdfDocument.Open(certified, options)).GetDecodedData(), GetContent(PdfDocument.Open(attacked, options)).GetDecodedData());
                return (certified, attacked, options);
            }

            default:
                throw new ArgumentOutOfRangeException(nameof(entry));
        }

        static byte[] CreateFile(string alternateCatalog) => new HandWrittenPdf()
            .Add(1, "<< /Type /Catalog /Pages 2 0 R >>")
            .Add(2, "<< /Type /Pages /Kids [3 0 R] /Count 1 >>")
            .Add(3, "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 100 100] >>")
            .Add(7, "<< /Type /Pages /Kids [8 0 R] /Count 1 >>")
            .Add(8, "<< /Type /Page /Parent 7 0 R /MediaBox [0 0 100 100] /Contents 9 0 R >>")
            .Add(9, HandWrittenPdf.Stream("1 0 0 rg 0 0 100 100 re f"))
            .Add(50, alternateCatalog)
            .ToArray();
    }

    /// <summary>Gets an entry of the trailer of a file, written as in a file.</summary>
    private static string GetTrailerEntry(byte[] file, PdfName key, PdfReadOptions? options = null) => Serialize(PdfDocument.Open(file, options).Trailer[key]!);

    private static string Serialize(PdfObject value)
    {
        var writer = new Writing.PdfByteWriter(64);
        Writing.PdfObjectSerializer.Write(writer, value, Writing.ReferenceWriter.Identity);
        return Encoding.Latin1.GetString(writer.WrittenSpan);
    }

    /// <summary>
    /// Creates a file whose objects are where their entries say, the same file where an object is not (with the same
    /// length), and the update that changes this object in the second one without a cross-reference entry. The length of
    /// the file the certificate signs depends on the certificate.
    /// </summary>
    private static (byte[] Original, byte[] Shadowed, int ObjectNumber, Func<byte[], byte[]> Append) CreateShadowAttack(string attack, X509Certificate2 certificate)
    {
        const string Replacement = "1 0 0 rg 0 0 100 100 re f";
        static string Trailer(byte[] file) => $"<< /Size 1000 /Root {((PdfReference)PdfDocument.Open(file).Trailer[PdfNames.Root]!).ObjectNumber} 0 R /Prev {{prev}} >>";
        switch (attack)
        {
            case "WrongEntry":
            {
                // The entry of the content of the page is the offset of the header of the catalog
                var original = CreateTwoPagesFile();
                var shadowed = CreateTwoPagesFile();
                shadowed.EntryOffsets[5] = "%PDF-1.7\n".Length;
                return (original.ToArray(), shadowed.ToArray(), 5, file => HandWrittenPdf.AppendUpdate(file, [], Trailer(file), unlisted: [(5, HandWrittenPdf.Stream(Replacement))]));
            }

            case "StreamLengthPastTheEnd":
            {
                // The /Length of the content of the page goes past the end of the signed revision: its data ends at its
                // endstream keyword, until the update appends the bytes its /Length counts
                const string Content = "0 0 10 10 re f";
                const int Length = 12_000;
                var original = CreateTwoPagesFile(HandWrittenPdf.Stream(Content).Replace("/Length 14", "/Length 0000000014", StringComparison.Ordinal)).ToArray();
                var shadowed = CreateTwoPagesFile(HandWrittenPdf.Stream(Content).Replace("/Length 14", "/Length " + Length.ToString("D10", CultureInfo.InvariantCulture), StringComparison.Ordinal)).ToArray();
                var dataStart = Encoding.Latin1.GetString(shadowed).IndexOf(Content, StringComparison.Ordinal);
                return (original, shadowed, 5, file =>
                {
                    Assert.HasCountLessThan(dataStart + Length, file);
                    var padding = "\n" + Replacement + "\n";
                    padding = padding.PadRight(dataStart + Length - file.Length) + "\nendstream\nendobj\n";
                    return HandWrittenPdf.AppendUpdate([.. file, .. Encoding.Latin1.GetBytes(padding)], [], Trailer(file));
                });
            }

            case "StreamLengthToTheEndOfTheRevision":
            {
                // The /Length of the content of the page ends at the end of the signed revision: the endstream keyword after
                // it is missing there, and its data ends at its first endstream keyword. The update starts with the keyword:
                // the /Length is right, and the data runs to the end of the signed revision
                const string Content = "0 0 10 10 re f";
                var original = CreateTwoPagesFile(HandWrittenPdf.Stream(Content).Replace("/Length 14", "/Length 0000000014", StringComparison.Ordinal)).ToArray();
                var revisionLength = PdfSigner.Sign(PdfDocument.Open(original), new PdfSignatureOptions(certificate) { Certification = PdfCertificationLevel.NoChanges }).Length;
                var length = revisionLength - Encoding.Latin1.GetString(original).IndexOf(Content, StringComparison.Ordinal);
                var shadowed = CreateTwoPagesFile(HandWrittenPdf.Stream(Content).Replace("/Length 14", "/Length " + length.ToString("D10", CultureInfo.InvariantCulture), StringComparison.Ordinal)).ToArray();
                return (original, shadowed, 5, file => HandWrittenPdf.AppendUpdate([.. file, .. "\nendstream\nendobj\n"u8], [], Trailer(file)));
            }

            case "WrongObjectStreamEntry":
            {
                // The entry of the object stream (object 6) is the offset of the header of the catalog
                var original = CreateObjectStreamFile();
                var shadowed = CreateObjectStreamFile();
                shadowed.EntryOffsets[6] = "%PDF-1.7\n".Length;
                const string Data = "4 0 5 11 (replaced) (same)";
                return (original.ToArray(), shadowed.ToArray(), 4, file => HandWrittenPdf.AppendUpdate(file, [], Trailer(file), unlisted: [(6, HandWrittenPdf.Stream(Data, " /Type /ObjStm /N 2 /First 9"))]));
            }
            case "ObjectMissingFromItsObjectStream":
            {
                // The object stream of the entry of object 4 does not have it (its first object is numbered 9): the object
                // is looked for in the file, where the update appends it without an entry (fuzz regression)
                var original = CreateObjectStreamFile().ToArray();
                var shadowed = Encoding.Latin1.GetBytes(Encoding.Latin1.GetString(original).Replace("stream\n4 0 5 11 ", "stream\n9 0 5 11 ", StringComparison.Ordinal));
                Assert.NotEqual(original, shadowed);
                return (original, shadowed, 4, file => HandWrittenPdf.AppendUpdate(file, [], Trailer(file), unlisted: [(4, "(replaced)")]));
            }

            default:
                throw new ArgumentOutOfRangeException(nameof(attack));
        }

        static HandWrittenPdf CreateTwoPagesFile(string? content = null) => new HandWrittenPdf()
            .Add(1, "<< /Type /Catalog /Pages 2 0 R /Custom 6 0 R >>")
            .Add(2, "<< /Type /Pages /Kids [3 0 R 4 0 R] /Count 2 >>")
            .Add(3, "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 100 100] >>")
            .Add(4, "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 100 100] /Contents 5 0 R >>")
            .Add(5, content ?? HandWrittenPdf.Stream("0 0 10 10 re f"))
            .Add(6, "<< /Value 1 >>");

        static HandWrittenPdf CreateObjectStreamFile() => new HandWrittenPdf { UseXrefStream = true }
            .Add(1, "<< /Type /Catalog /Pages 2 0 R /Custom 4 0 R >>")
            .Add(2, "<< /Type /Pages /Kids [3 0 R] /Count 1 >>")
            .Add(3, "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 100 100] >>")
            .Add(4, "(original)")
            .Add(5, "(same)")
            .Compress(4, 5);
    }

    /// <summary>
    /// Certifies a file, then replaces it in the certified file with a file of the same length, and signs again: the
    /// certification of a file that another signer saved as it was.
    /// </summary>
    private static byte[] CertifyThenReplaceOriginal(byte[] original, byte[] replacement, X509Certificate2 certificate)
    {
        Assert.HasCount(original.Length, replacement);
        var certified = PdfSigner.Sign(PdfDocument.Open(original), new PdfSignatureOptions(certificate) { Certification = PdfCertificationLevel.NoChanges });
        Assert.Equal(original, certified.AsSpan(0, original.Length).ToArray());

        // adbe.pkcs7.detached has the same length as ETSI.CAdES.detached: the offsets do not change
        var replaced = Encoding.Latin1.GetBytes(Encoding.Latin1.GetString(certified).Replace("/ETSI.CAdES.detached", "/adbe.pkcs7.detached", StringComparison.Ordinal));
        replacement.CopyTo(replaced, 0);
        return ReplaceSignature(replaced, content => SignWithAttributes(content, certificate, includeSigningTime: true));
    }

    private static PdfDocument CreateTwoPages() => PdfDocument.Open(new HandWrittenPdf()
        .Add(1, "<< /Type /Catalog /Pages 2 0 R /Custom 6 0 R >>")
        .Add(2, "<< /Type /Pages /Kids [3 0 R 4 0 R] /Count 2 >>")
        .Add(3, "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 100 100] >>")
        .Add(4, "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 100 100] /Contents 5 0 R >>")
        .Add(5, HandWrittenPdf.Stream("0 0 10 10 re f"))
        .Add(6, "<< /Value 1 >>")
        .ToArray());

    private static PdfStream GetContent(PdfDocument document) => document.Pages[1].Dictionary.Get<PdfStream>(PdfNames.Contents)!;

    private static void AssertIsForbidden(byte[] file)
    {
        var signature = PdfSignatureVerifier.Verify(file).Single();
        Assert.True(signature.IsDocumentIntact);
        Assert.Contains(PdfModificationKind.Other, signature.Modifications.Select(modification => modification.Kind));
        Assert.False(signature.AreModificationsPermitted);
    }
}
