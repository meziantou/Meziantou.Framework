using System.Security.Cryptography;
using System.Security.Cryptography.Pkcs;
using System.Security.Cryptography.X509Certificates;
using Meziantou.Framework.Fuzzing;
using Meziantou.Framework.Pdf.Objects;
using Meziantou.Framework.Pdf.Signing;

namespace Meziantou.Framework.Pdf.Fuzz;

public static partial class PdfFuzzTargets
{
    private static readonly string[] SignedFileTokens =
    [
        "/ByteRange [0 ", "/ByteRange", "/Contents", "/Contents <", "00>", "<30", "/SubFilter", "/ETSI.CAdES.detached", "/adbe.pkcs7.detached", "/adbe.pkcs7.sha1", "/ETSI.RFC3161",
        "/Type /Sig", "/Type /DocTimeStamp", "/FT /Sig", "/FT /Tx", "/Fields", "/AcroForm", "/Annots", "/Kids", "/Parent", "/V", "/DV", "/AP", "/AA", "/A", "/Rect", "/F 36", "/F 2", "/Lock", "/Opt", "/Ff",
        "/Reference", "/TransformMethod", "/TransformParams", "/DocMDP", "/FieldMDP", "/Action", "/Include", "/Exclude", "/All", "/P 1", "/P 3",
        "/DSS", "/VRI", "/Certs", "/CRLs", "/OCSPs", "xref", "trailer", "startxref", "/Prev", "/Root", "%%EOF", "obj", "endobj", "stream", "endstream", "0 R", "null",
    ];

    private static byte[][] SignedDataTokens =>
    FuzzDictionary.Binary([
        FuzzDictionary.Bytes(0x30, 0x80), FuzzDictionary.Bytes(0x30, 0x82), FuzzDictionary.Bytes(0x31, 0x00), FuzzDictionary.Bytes(0x00, 0x00), FuzzDictionary.Bytes(0x24, 0x80), FuzzDictionary.Bytes(0x04, 0x00),
        FuzzDictionary.Bytes(0xA0, 0x80), FuzzDictionary.Bytes(0xA0, 0x02, 0x04, 0x00), FuzzDictionary.Bytes(0xA0, 0x00), FuzzDictionary.Bytes(0x02, 0x01, 0x01), FuzzDictionary.Bytes(0x02, 0x01, 0x03),
        FuzzDictionary.Bytes(0x06, 0x09, 0x2A, 0x86, 0x48, 0x86, 0xF7, 0x0D, 0x01, 0x07, 0x01), // id-data
        FuzzDictionary.Bytes(0x06, 0x09, 0x2A, 0x86, 0x48, 0x86, 0xF7, 0x0D, 0x01, 0x07, 0x02), // id-signedData
        FuzzDictionary.Bytes(0x06, 0x0B, 0x2A, 0x86, 0x48, 0x86, 0xF7, 0x0D, 0x01, 0x09, 0x10, 0x01, 0x04), // id-ct-TSTInfo
    ]);

    /// <summary>
    /// The input is a signed file: the verification only throws <see cref="PdfException"/>, and a valid signature covers
    /// its revision. An update that changes nothing keeps the signatures that are valid, and one that changes a byte the
    /// signature covers does not.
    /// </summary>
    [FuzzTarget("pdf-signature-verification", MaxLength = 32 * 1024)]
    [FuzzSeedSource(nameof(GetSignedFileSeeds))]
    [FuzzDictionary(nameof(SignedFileTokens))]
    internal static void SignatureVerification(ReadOnlySpan<byte> data)
    {
        var file = data.ToArray();
        IReadOnlyList<PdfSignatureInfo> signatures;
        PdfDocument document;
        try
        {
            document = PdfDocument.Open(file, ReadOptions);
            signatures = PdfSignatureVerifier.Verify(file, ReadOptions, new PdfSignatureVerificationOptions());
        }
        catch (PdfException)
        {
            return;
        }

        var validationData = PdfSignatureVerifier.GetValidationData(file, ReadOptions);
        FuzzAssert.True(validationData.OcspResponses.Distinct(ByteArrayComparer.Instance).Count() == validationData.OcspResponses.Count, "The validation data has the same OCSP response twice");
        FuzzAssert.True(validationData.CertificateRevocationLists.Distinct(ByteArrayComparer.Instance).Count() == validationData.CertificateRevocationLists.Count, "The validation data has the same revocation list twice");
        foreach (var signature in signatures)
        {
            FuzzAssert.True(signature.IsTrusted is not null, "The trust of a signature is not evaluated");
            if (signature.CoversWholeDocument)
            {
                FuzzAssert.True(signature.Modifications.Count == 0 && signature.AreModificationsPermitted, "A signature that covers the whole document has modifications");
            }

            if (signature.IsDocumentIntact)
            {
                var ranges = signature.ByteRanges;
                FuzzAssert.True(ranges.Count == 2 && ranges[0].Offset == 0 && ranges[0].Length < ranges[1].Offset && ranges[1].Offset + ranges[1].Length <= file.Length, "The ranges of an intact signature do not cover a revision of the file");
            }
        }

        var valid = signatures.Where(signature => signature.IsValid).ToList();
        if (valid.Count == 0 || document.Reader is not { IsRepaired: false } reader || document.Trailer[PdfNames.Root] is not PdfReference root)
            return;

        // The same trailer again
        var identifier = document.Trailer.ContainsKey(PdfNames.ID) || document.Trailer.ContainsKey(PdfNames.Encrypt);
        if (identifier)
            return;

        var update = string.Create(CultureInfo.InvariantCulture, $"\nxref\n0 1\n0000000000 65535 f \ntrailer\n<< /Size {document.Trailer.GetInteger(PdfNames.Size)} /Root {root.ObjectNumber} {root.Generation} R /Prev {reader.LastXrefOffset} >>\nstartxref\n{file.Length + 1}\n%%EOF\n");
        byte[] updated = [.. file, .. Encoding.ASCII.GetBytes(update)];
        if (PdfDocument.Open(updated, ReadOptions).Reader is { IsRepaired: false } && !reader.HasObjectsAffectedByAppendedBytes)
        {
            var after = PdfSignatureVerifier.Verify(updated, ReadOptions);
            foreach (var signature in valid)
            {
                var same = after.FirstOrDefault(item => item.FieldName == signature.FieldName && item.ByteRanges.SequenceEqual(signature.ByteRanges));
                FuzzAssert.True(same is { IsDocumentIntact: true, IsSignatureValid: true, CoversWholeDocument: false }, "An update that changes nothing makes a signature invalid");
            }
        }

        // The header of the file is covered by all the signatures
        var changed = (byte[])file.Clone();
        changed[0] ^= 1;
        try
        {
            FuzzAssert.False(PdfSignatureVerifier.Verify(changed, ReadOptions).Any(signature => signature.IsValid), "A signature is valid although a byte it covers changed");
        }
        catch (PdfException)
        {
        }
    }

    /// <summary>
    /// The input is a PDF file whose fields change: moving a field, hiding it or giving it an action is never the filling of
    /// a form, and any change of a field, or of an object it references, is refused by the lock of the field, whatever other
    /// field uses the object.
    /// </summary>
    [FuzzTarget("pdf-field-modifications", MaxLength = 16 * 1024)]
    [FuzzSeedSource(nameof(GetFormSeeds))]
    [FuzzDictionary(nameof(SignedFileTokens))]
    internal static void FieldModifications(ReadOnlySpan<byte> data)
    {
        try
        {
            var file = data.ToArray();
            var signed = PdfDocument.Open(file, ReadOptions);
            if (signed.Reader is not { IsRepaired: false } reader || reader.HasObjectsAffectedByAppendedBytes)
                return;

            // Without a signature, and with one that covers the file before the field is added: the signature of another field
            foreach (var hasSignature in new[] { false, true })
            {
                if (!AddVisibleSignatureField(file, hasSignature, out var withField))
                    continue;

                var analyzer = new PdfModificationAnalyzer(signed, new PdfModificationAnalyzer.CurrentDocument(withField));
                FuzzAssert.False(analyzer.GetModifications(PdfCertificationLevel.FormFillingAndAnnotations, fieldLock: null).ArePermitted, "A signature field that is not signed and shows an appearance is added, and the modification is permitted");
            }

            foreach (var field in PdfSignatureFields.GetFields(signed).Where(field => field.Reference is not null && field.Name.Length > 0).DistinctBy(field => field.Reference!.ObjectNumber).Take(4))
            {
                var fieldLock = new PdfFieldLock(PdfFieldLockAction.Include, [field.Name]);
                foreach (var key in new[] { "Rect", "F", "AA", "V" })
                {
                    if (!Change(file, field.Reference!, dictionary => dictionary[PdfName.Create(key)] = new PdfDictionary { [PdfName.Create("Fuzz")] = PdfInteger.Get(1) }, out var current))
                        continue;

                    // A signature field can be signed by the change of its value; its lock still refuses it
                    var analyzer = new PdfModificationAnalyzer(signed, new PdfModificationAnalyzer.CurrentDocument(current));
                    FuzzAssert.False(analyzer.GetModifications(level: null, fieldLock).ArePermitted, $"The /{key} of a locked field changes, and the modification is permitted");
                    if (key != "V")
                    {
                        FuzzAssert.False(field.Type != "Sig" && analyzer.GetModifications(PdfCertificationLevel.FormFilling, fieldLock: null).ArePermitted, $"The /{key} of a field changes, and the modification is permitted as the filling of a form");
                    }
                }

                // An object that the value or the appearance of the field references
                foreach (var key in new[] { "V", "DV", "Opt", "AP" })
                {
                    var target = field.Field[PdfName.Create(key)] as PdfReference ?? (field.Field[PdfName.Create(key)] as PdfDictionary)?[PdfNames.N] as PdfReference;
                    if (target is null || !IsPlainObject(signed, target) || !Replace(file, target, PdfString.FromText("fuzz"), out var current))
                        continue;

                    var analyzer = new PdfModificationAnalyzer(signed, new PdfModificationAnalyzer.CurrentDocument(current));
                    FuzzAssert.False(analyzer.GetModifications(level: null, fieldLock).ArePermitted, $"An object of the /{key} of a locked field changes, and the modification is permitted");
                }
            }
        }
        catch (PdfException)
        {
        }

        // An object that is only a value: not a field, a page or an annotation, which have their own rules
        static bool IsPlainObject(PdfDocument document, PdfReference reference) => reference.Resolve() is PdfString or PdfArray or PdfStream
            && !document.Pages.Any(page => page.Dictionary[PdfNames.Annots] is PdfReference annotations && annotations.ObjectNumber == reference.ObjectNumber)
            && !document.Pages.Any(page => page.Dictionary.GetResolved(PdfNames.Annots) is PdfArray annotations && annotations.Any(item => item is PdfReference annotation && annotation.ObjectNumber == reference.ObjectNumber));

        static bool AddVisibleSignatureField(byte[] file, bool hasSignature, [System.Diagnostics.CodeAnalysis.NotNullWhen(true)] out PdfDocument? current)
        {
            var document = PdfDocument.Open(file, ReadOptions);
            current = null;
            if (document.Pages.Count == 0 || document.Pages[0].Reference is null || document.Catalog.GetResolved(PdfNames.AcroForm) is not PdfDictionary form
                || form.GetResolved(PdfName.Create("Fields")) is not PdfArray fields || document.Pages[0].Dictionary.GetResolved(PdfNames.Annots) is not PdfArray annotations)
            {
                return false;
            }

            var appearance = new PdfStream(new PdfDictionary { [PdfNames.Subtype] = PdfName.Create("Form"), [PdfNames.BBox] = PdfArray.FromNumbers(0, 0, 9, 9) }, "0 0 9 9 re f"u8.ToArray());
            var field = document.Objects.Add(new PdfDictionary
            {
                [PdfNames.Type] = PdfNames.Annot,
                [PdfNames.Subtype] = PdfName.Create("Widget"),
                [PdfName.Create("FT")] = PdfName.Create("Sig"),
                [PdfName.Create("T")] = PdfString.FromText("Fuzz"),
                [PdfNames.Rect] = PdfArray.FromNumbers(0, 0, 9, 9),
                [PdfNames.P] = document.Pages[0].Reference,
                [PdfName.Create("AP")] = new PdfDictionary { [PdfNames.N] = document.Objects.Add(appearance) },
            });
            if (hasSignature)
            {
                ((PdfDictionary)field.Resolve())[PdfName.Create("V")] = new PdfDictionary
                {
                    [PdfNames.Type] = PdfName.Create("Sig"),
                    [PdfNames.Contents] = PdfString.FromText("fuzz"),
                    [PdfName.Create("ByteRange")] = new PdfArray(PdfInteger.Get(0), PdfInteger.Get(1), PdfInteger.Get(2), PdfInteger.Get(file.Length - 2)),
                };
            }

            fields.Add(field);
            annotations.Add(field);
            return Save(document, out current);
        }

        static bool Change(byte[] file, PdfReference reference, Action<PdfDictionary> change, [System.Diagnostics.CodeAnalysis.NotNullWhen(true)] out PdfDocument? current)
        {
            var document = PdfDocument.Open(file, ReadOptions);
            current = null;
            if (document.Objects.GetEntry(reference.ObjectNumber) is not { } entry || document.Objects.Resolve(entry.Reference) is not PdfDictionary dictionary)
                return false;

            change(dictionary);
            return Save(document, out current);
        }

        static bool Replace(byte[] file, PdfReference reference, PdfObject value, [System.Diagnostics.CodeAnalysis.NotNullWhen(true)] out PdfDocument? current)
        {
            var document = PdfDocument.Open(file, ReadOptions);
            current = null;
            if (document.Objects.GetEntry(reference.ObjectNumber) is not { } entry || entry.Reference.Generation != reference.Generation)
                return false;

            document.Objects.Set(entry.Reference, value);
            return Save(document, out current);
        }

        static bool Save(PdfDocument document, [System.Diagnostics.CodeAnalysis.NotNullWhen(true)] out PdfDocument? current)
        {
            using var stream = new MemoryStream();
            document.SaveIncremental(stream);
            current = PdfDocument.Open(stream.ToArray(), ReadOptions);
            return current.Reader is { IsRepaired: false };
        }
    }

    /// <summary>
    /// The input is the CMS signed data of a signature: reading its encapsulated content does not throw, and finds the same
    /// content as <see cref="SignedCms"/>.
    /// </summary>
    [FuzzTarget("pdf-signature-content", MaxLength = 8 * 1024)]
    [FuzzSeedSource(nameof(GetSignedDataSeeds))]
    [FuzzDictionary(nameof(SignedDataTokens))]
    internal static void SignatureContent(ReadOnlySpan<byte> data)
    {
        var isRead = CmsSignature.TryReadEncapsulatedContent(data.ToArray(), out var contentType, out var hasContent);
        var cms = new SignedCms(new ContentInfo([]), detached: false);
        try
        {
            cms.Decode(data);
        }
        catch (CryptographicException)
        {
            return;
        }

        FuzzAssert.True(isRead, "The content of signed data that .NET reads is not read");
        FuzzAssert.Equal(cms.ContentInfo.ContentType.Value, contentType, "The type of the content is not the one that .NET reads");
        FuzzAssert.True(hasContent || cms.ContentInfo.Content.Length == 0, "The signed data has a content that is not found");
    }

    private static IEnumerable<(string Name, byte[] Data)> GetSignedFileSeeds()
    {
        using var certificate = CreateFuzzCertificate();
        var file = CreateFormDocument().ToByteArray();
        var signed = PdfSigner.Sign(PdfDocument.Open(file), new PdfSignatureOptions(certificate) { ReservedSize = 1200, Certification = PdfCertificationLevel.FormFilling, FieldLock = new PdfFieldLock(PdfFieldLockAction.Include, ["Locked"]) });
        yield return ("certified", signed);

        var filled = PdfDocument.Open(signed);
        filled.Form.FindField("Name")!.Value = "Filled";
        using (var stream = new MemoryStream())
        {
            filled.SaveIncremental(stream);
            yield return ("filled", stream.ToArray());
        }

        var second = PdfSigner.Sign(filled, new PdfSignatureOptions(certificate) { ReservedSize = 1200 });
        yield return ("signed-twice", second);
        var validationData = new PdfValidationData();
        validationData.Certificates.Add(certificate);
        yield return ("validation-data", PdfSigner.AddValidationData(PdfDocument.Open(second), validationData));
        var selfIssued = CreateFileSignedThroughSelfIssuedCertificate(file);
        yield return ("self-issued-intermediate", selfIssued);
        yield return ("repeated-validation-data", RepeatValidationData(selfIssued));
        yield return ("not-signed", file);
    }

    /// <summary>Adds the streams of the document security store again, and copies of them, with an OCSP response of the name of the authority.</summary>
    private static byte[] RepeatValidationData(byte[] file)
    {
        var document = PdfDocument.Open(file);
        var store = (PdfDictionary)document.Catalog.GetResolved(PdfName.Create("DSS"))!;
        using var authorityKey = RSA.Create(2048);
        var now = new DateTimeOffset(2026, 1, 2, 3, 4, 5, TimeSpan.Zero);
        using var authority = new CertificateRequest("CN=Fuzz authority", authorityKey, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1).CreateSelfSigned(now.AddDays(-1), now.AddYears(2));
        store[PdfName.Create("OCSPs")] = new PdfArray(document.Objects.Add(new PdfStream([], CreateOcspResponse(authority, authorityKey, now, revoked: false))));
        foreach (var name in new[] { "Certs", "CRLs", "OCSPs" })
        {
            var array = (PdfArray)store.GetResolved(PdfName.Create(name))!;
            foreach (var item in array.ToArray())
            {
                array.Add(item);
                array.Add(document.Objects.Add(new PdfStream([], ((PdfStream)PdfReference.ResolveIfReference(item)!).GetDecodedData())));
            }
        }

        using var stream = new MemoryStream();
        document.SaveIncremental(stream);
        return stream.ToArray();
    }

    /// <summary>A file whose signer has a certificate of an authority that renewed its key: the certificate of the new key has the name of the root, which signed it.</summary>
    private static byte[] CreateFileSignedThroughSelfIssuedCertificate(byte[] file)
    {
        var now = new DateTimeOffset(2026, 1, 2, 3, 4, 5, TimeSpan.Zero);
        using var rootKey = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        using var intermediateKey = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        using var signerKey = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        using var root = CreateAuthorityRequest(rootKey).CreateSelfSigned(now.AddDays(-1), now.AddYears(2));
        var intermediateRequest = CreateAuthorityRequest(intermediateKey);
        intermediateRequest.CertificateExtensions.Add(X509AuthorityKeyIdentifierExtension.CreateFromCertificate(root, includeKeyIdentifier: true, includeIssuerAndSerial: false));
        using var intermediate = intermediateRequest.Create(root, now, now.AddYears(1), [2]);
        using var intermediateWithKey = intermediate.CopyWithPrivateKey(intermediateKey);
        using var signer = new CertificateRequest("CN=Fuzz signer", signerKey, HashAlgorithmName.SHA256).Create(intermediateWithKey, now, now.AddYears(1), [3]);
        using var signerWithKey = signer.CopyWithPrivateKey(signerKey);
        var options = new PdfSignatureOptions(signerWithKey) { ReservedSize = 2400 };
        options.Certificates.Add(intermediate);
        var validationData = new PdfValidationData();
        validationData.Certificates.Add(root);
        validationData.CertificateRevocationLists.Add(new CertificateRevocationListBuilder().Build(root, 1, now.AddDays(7), HashAlgorithmName.SHA256, thisUpdate: now));
        return PdfSigner.AddValidationData(PdfDocument.Open(PdfSigner.Sign(PdfDocument.Open(file), options)), validationData);

        static CertificateRequest CreateAuthorityRequest(ECDsa key)
        {
            var request = new CertificateRequest("CN=Fuzz authority", key, HashAlgorithmName.SHA256);
            request.CertificateExtensions.Add(new X509BasicConstraintsExtension(certificateAuthority: true, hasPathLengthConstraint: false, 0, critical: true));
            request.CertificateExtensions.Add(new X509SubjectKeyIdentifierExtension(request.PublicKey, critical: false));
            return request;
        }
    }

    private static IEnumerable<(string Name, byte[] Data)> GetFormSeeds()
    {
        yield return ("form", CreateFormDocument().ToByteArray());
        foreach (var seed in GetSignedFileSeeds())
        {
            yield return seed;
        }
    }

    private static IEnumerable<(string Name, byte[] Data)> GetSignedDataSeeds()
    {
        using var certificate = CreateFuzzCertificate();
        foreach (var isDetached in new[] { false, true })
        {
            var cms = new SignedCms(new ContentInfo("content"u8.ToArray()), isDetached);
            cms.ComputeSignature(new CmsSigner(certificate) { DigestAlgorithm = new Oid("2.16.840.1.101.3.4.2.1") }, silent: true);
            yield return (isDetached ? "detached" : "encapsulated", cms.Encode());
        }
    }

    /// <summary>A form whose fields share a font and an appearance, and have values that are objects of their own.</summary>
    private static PdfDocument CreateFormDocument()
    {
        var document = new PdfDocument();
        var page = document.Pages.Add(PdfSize.A4);
        document.Form.AddTextField(page, "Name", new PdfRectangle(10, 10, 100, 30));
        document.Form.AddTextField(page, "Locked", new PdfRectangle(10, 40, 100, 60));
        var name = document.Form.FindField("Name")!.Dictionary;
        var locked = document.Form.FindField("Locked")!.Dictionary;
        name[PdfName.Create("V")] = document.Objects.Add(PdfString.FromText("Jane"));
        locked[PdfName.Create("V")] = document.Objects.Add(PdfString.FromText("100"));
        locked[PdfName.Create("DV")] = locked[PdfName.Create("V")];
        locked[PdfName.Create("AP")] = name[PdfName.Create("AP")];
        return document;
    }

    private static X509Certificate2 CreateFuzzCertificate()
    {
        var now = new DateTimeOffset(2026, 1, 2, 3, 4, 5, TimeSpan.Zero);
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        return new CertificateRequest("CN=Fuzz signer", key, HashAlgorithmName.SHA256).CreateSelfSigned(now.AddDays(-1), now.AddYears(1));
    }
}
