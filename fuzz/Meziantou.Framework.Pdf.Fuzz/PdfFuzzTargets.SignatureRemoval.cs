using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using Meziantou.Framework.Fuzzing;
using Meziantou.Framework.Pdf.Objects;
using Meziantou.Framework.Pdf.Signing;

namespace Meziantou.Framework.Pdf.Fuzz;

public static partial class PdfFuzzTargets
{
    // The members of the responses of the Cloud Signature Consortium API v2
    private static readonly string[] CscTokens =
    [
        "{", "}", "[", "]", ":", ",", "\"", "null", "true", "false", "\"key\"", "\"status\"", "\"algo\"", "\"len\"", "\"cert\"", "\"certificates\"", "\"auth\"",
        "\"mode\"", "\"expression\"", "\"objects\"", "\"type\"", "\"id\"", "\"format\"", "\"label\"", "\"description\"", "\"authMode\"", "\"multisign\"",
        "\"SAD\"", "\"signatures\"", "\"error\"", "\"error_description\"", "\"explicit\"", "\"implicit\"", "\"oauth2code\"", "\"enabled\"", "\"disabled\"",
        "\"PIN\"", "\"OTP\"", "\"Password\"", "\"MIIB\"", "\"AAAA\"", "==", "\\u0000",
    ];

    /// <summary>
    /// The first byte selects the response of a remote signing service (<c>credentials/info</c>, <c>credentials/authorize</c>
    /// or <c>signatures/signHash</c>), the rest is its JSON: the readers throw <see cref="InvalidDataException"/> only, and
    /// what they return is complete.
    /// </summary>
    [FuzzTarget("pdf-csc-response")]
    [FuzzSeedSource(nameof(GetCscResponseSeeds))]
    [FuzzDictionary(nameof(CscTokens))]
    internal static void CscResponse(byte kind, ReadOnlySpan<byte> json)
    {
        try
        {
            switch (kind % 4)
            {
                case 0:
                    var info = CscProtocol.ReadCredentialInfo(json);
                    FuzzAssert.True(info.Certificate?.Certificates is { Count: > 0 } certificates && certificates.TrueForAll(item => !string.IsNullOrEmpty(item)), "The information of a credential has no certificate");
                    break;
                case 1:
                    FuzzAssert.False(string.IsNullOrEmpty(CscProtocol.ReadAuthorize(json)), "The activation data is empty");
                    break;
                case 2:
                    var signature = CscProtocol.ReadSignHash(json);
                    FuzzAssert.True(signature.Length > 0, "The signature value is empty");
                    break;
                default:
                    _ = CscProtocol.ReadError(json);
                    break;
            }
        }
        catch (InvalidDataException)
        {
        }
    }

    private static IEnumerable<(string Name, byte[] Data)> GetCscResponseSeeds()
    {
        var now = new DateTimeOffset(2026, 1, 2, 3, 4, 5, TimeSpan.Zero);
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        using var certificate = new CertificateRequest("CN=Remote signer", key, HashAlgorithmName.SHA256).CreateSelfSigned(now.AddDays(-1), now.AddYears(1));
        var encoded = Convert.ToBase64String(certificate.RawData);
        yield return Seed("info-explicit", 0, $$"""{"key":{"status":"enabled","algo":["1.2.840.10045.2.1"],"len":256},"cert":{"status":"valid","certificates":["{{encoded}}","{{encoded}}"]},"auth":{"mode":"explicit","expression":"PIN AND OTP","objects":[{"type":"Password","id":"PIN","format":"N","label":"PIN"},{"type":"Password","id":"OTP","format":"N","label":"One-time password"}]},"multisign":1}""");
        yield return Seed("info-implicit", 0, $$"""{"key":{"status":"enabled","algo":["1.2.840.113549.1.1.1","1.2.840.113549.1.1.10"],"len":2048},"cert":{"certificates":["{{encoded}}"]},"authMode":"implicit"}""");
        yield return Seed("info-without-certificate", 0, """{"key":{"status":"disabled"},"cert":{"certificates":[]}}""");
        yield return Seed("authorize", 1, """{"SAD":"sad-1","expiresIn":300}""");
        yield return Seed("sign-hash", 2, """{"signatures":["MEUCIQDx"]}""");
        yield return Seed("sign-hash-invalid", 2, """{"signatures":["not base64!"]}""");
        yield return Seed("error", 3, """{"error":"invalid_request","error_description":"Invalid PIN or OTP"}""");

        static (string Name, byte[] Data) Seed(string name, byte kind, string json) => (name, [kind, .. Encoding.UTF8.GetBytes(json)]);
    }

    /// <summary>
    /// The first byte selects the options, the rest is a PDF file: once its signatures are removed, no field is signed
    /// (but the document time stamps the options keep), the catalog has no certification, and the signature flags of the
    /// form match its fields, before and after the document is saved.
    /// </summary>
    [FuzzTarget("pdf-signature-removal", MaxLength = 64 * 1024)]
    [FuzzSeedSource(nameof(GetSignatureRemovalSeeds))]
    [FuzzDictionary(nameof(PdfTokens))]
    internal static void SignatureRemoval(byte options, ReadOnlySpan<byte> data)
    {
        var removalOptions = new PdfSignatureRemovalOptions
        {
            RemoveFields = (options & 1) != 0,
            IncludeDocumentTimestamps = (options & 2) == 0,
            RemoveValidationData = (options & 4) == 0,
        };
        try
        {
            var document = PdfDocument.Open(data.ToArray(), ReadOptions);
            var result = document.RemoveSignatures(removalOptions);
            CheckSignaturesRemoved(document, removalOptions);
            FuzzAssert.True(result.RemovedFields.Count + result.ClearedFields.Count == 0 || result.Warnings.Count > 0, "Signatures were removed without the warning of the incremental save");

            var saved = PdfDocument.Open(document.ToByteArray(), ReadOptions);
            CheckSignaturesRemoved(saved, removalOptions);
        }
        catch (PdfException)
        {
        }
        catch (InvalidOperationException ex) when (IsObjectNumberExhausted(ex))
        {
            // The file uses the highest object numbers: no appearance stream can be added
        }
    }

    private static void CheckSignaturesRemoved(PdfDocument document, PdfSignatureRemovalOptions options)
    {
        var hasSignatureField = false;
        var hasSignedField = false;
        foreach (var entry in PdfSignatureFields.GetFields(document))
        {
            if (entry.Type != "Sig")
                continue;

            hasSignatureField = true;
            if (entry.Field.GetResolved(PdfSignatureFields.ValueName) is not PdfDictionary signature)
                continue;

            hasSignedField = true;
            FuzzAssert.True(!options.IncludeDocumentTimestamps && PdfSignatureFields.IsDocumentTimestamp(signature), $"The field '{entry.Name}' is still signed");
        }

        FuzzAssert.True(document.Catalog.Get<PdfDictionary>(PdfSignatureFields.PermsName)?.ContainsKey(PdfSignatureFields.DocMdpName) != true, "The document is still certified");
        if (document.Form.Dictionary is { } form)
        {
            var expected = hasSignedField ? 3 : hasSignatureField ? 1 : 0;
            FuzzAssert.Equal(expected, (int)form.GetInteger(PdfSignatureFields.SigFlagsName, 0), "The signature flags do not match the fields");
        }
    }

    private static IEnumerable<(string Name, byte[] Data)> GetSignatureRemovalSeeds()
    {
        foreach (var (name, data) in GetPdfSeeds())
        {
            yield return (name, [0, .. data]);
        }

        var now = new DateTimeOffset(2026, 1, 2, 3, 4, 5, TimeSpan.Zero);
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        using var certificate = new CertificateRequest("CN=Fuzz signer", key, HashAlgorithmName.SHA256).CreateSelfSigned(now.AddDays(-1), now.AddYears(1));
        var document = new PdfDocument();
        var page = document.Pages.Add(PdfSize.A5);
        document.Form.AddSignatureField(page, "Unsigned", new PdfRectangle(300, 100, 400, 150));
        var unsigned = document.ToByteArray();

        var certified = PdfSigner.Sign(PdfDocument.Open(unsigned), new PdfSignatureOptions(certificate) { SigningTime = now, Certification = PdfCertificationLevel.FormFilling, Appearance = new PdfSignatureAppearance(0, new PdfRectangle(50, 100, 250, 150)) });
        yield return ("certified", [0, .. certified]);
        yield return ("certified-remove-fields", [1, .. certified]);

        var twice = PdfSigner.Sign(PdfDocument.Open(certified), new PdfSignatureOptions(certificate) { SigningTime = now, FieldName = "Unsigned" });
        var validationData = new PdfValidationData();
        validationData.Certificates.Add(certificate);
        var withValidationData = PdfSigner.AddValidationData(PdfDocument.Open(twice), validationData);
        yield return ("validation-data", [0, .. withValidationData]);
        yield return ("validation-data-kept", [4, .. withValidationData]);
    }
}
