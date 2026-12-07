using System.Formats.Asn1;
using System.Numerics;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using Meziantou.Framework.Fuzzing;
using Meziantou.Framework.Pdf.Signing;

namespace Meziantou.Framework.Pdf.Fuzz;

public static partial class PdfFuzzTargets
{
    // The DER tags and values of the revocation lists (RFC 5280) and of the OCSP responses (RFC 6960)
    private static string[] RevocationTokens =>
    [
        FuzzTarget.BinaryToken(0x30, 0x82), FuzzTarget.BinaryToken(0x30, 0x81), FuzzTarget.BinaryToken(0x02, 0x01, 0x01), FuzzTarget.BinaryToken(0x05, 0x00),
        FuzzTarget.BinaryToken(0x17, 0x0D), FuzzTarget.BinaryToken(0x18, 0x0F), FuzzTarget.BinaryToken(0x03, 0x82), FuzzTarget.BinaryToken(0x04, 0x14), FuzzTarget.BinaryToken(0x04, 0x20),
        FuzzTarget.BinaryToken(0x0A, 0x01, 0x00), FuzzTarget.BinaryToken(0x0A, 0x01, 0x01), FuzzTarget.BinaryToken(0x80, 0x00), FuzzTarget.BinaryToken(0x82, 0x00),
        FuzzTarget.BinaryToken(0xA0, 0x03, 0x02, 0x01, 0x01), FuzzTarget.BinaryToken(0xA0), FuzzTarget.BinaryToken(0xA1), FuzzTarget.BinaryToken(0xA2),
        FuzzTarget.BinaryToken(0x06, 0x09, 0x2B, 0x06, 0x01, 0x05, 0x05, 0x07, 0x30, 0x01, 0x01), // id-pkix-ocsp-basic
        FuzzTarget.BinaryToken(0x06, 0x05, 0x2B, 0x0E, 0x03, 0x02, 0x1A), // SHA-1
        FuzzTarget.BinaryToken(0x06, 0x09, 0x2A, 0x86, 0x48, 0x86, 0xF7, 0x0D, 0x01, 0x01, 0x0B), // sha256WithRSAEncryption
        FuzzTarget.BinaryToken(0x06, 0x08, 0x2A, 0x86, 0x48, 0xCE, 0x3D, 0x04, 0x03, 0x02), // ecdsa-with-SHA256
    ];

    private static string[] PreparedSignatureTokens =>
    [
        FuzzTarget.BinaryToken(0x30, 0x82), FuzzTarget.BinaryToken(0x30, 0x00), FuzzTarget.BinaryToken(0x02, 0x01, 0x01), FuzzTarget.BinaryToken(0x04, 0x82),
        FuzzTarget.BinaryToken(0x0A, 0x01, 0x00), FuzzTarget.BinaryToken(0x0A, 0x01, 0x02), FuzzTarget.BinaryToken(0x01, 0x01, 0xFF), FuzzTarget.BinaryToken(0x01, 0x01, 0x00),
        FuzzTarget.BinaryToken(0x0C, 0x14), FuzzTarget.BinaryToken("http://tsa.example/"u8), FuzzTarget.BinaryToken("<0000"u8), FuzzTarget.BinaryToken("00>"u8),
        FuzzTarget.BinaryToken(0x06, 0x09, 0x60, 0x86, 0x48, 0x01, 0x65, 0x03, 0x04, 0x02, 0x01), // SHA-256
    ];

    private static FuzzTarget[] SigningTargets =>
    [
        new("pdf-revocation-data", RevocationData) { Seeds = GetRevocationDataSeeds, Dictionary = RevocationTokens, DictionaryEncoding = FuzzDictionaryEncoding.Binary },
        new("pdf-prepared-signature", PreparedSignature) { Seeds = GetPreparedSignatureSeeds, Dictionary = PreparedSignatureTokens, DictionaryEncoding = FuzzDictionaryEncoding.Binary },
    ];

    /// <summary>
    /// The input is a revocation list or an OCSP response, as the verifier reads them from a document: the readers do not
    /// throw, and what they read is inside the input.
    /// </summary>
    private static void RevocationData(ReadOnlySpan<byte> data)
    {
        var input = data.ToArray();
        if (CertificateRevocationListData.TryRead(input) is { } crl)
        {
            FuzzAssert.True(crl.SignedData.Length > 0 && crl.SignedData.Length < input.Length, "The signed part of a revocation list is not inside it");
            FuzzAssert.True(crl.Issuer.Length > 0, "A revocation list has no issuer");
            FuzzAssert.True(crl.RevokedCertificates.TrueForAll(entry => entry.SerialNumber.Length > 0), "A revoked certificate has no serial number");
        }

        if (OcspResponseData.TryRead(input) is { } ocsp)
        {
            FuzzAssert.True(ocsp.SignedData.Length > 0 && ocsp.SignedData.Length < input.Length, "The signed part of an OCSP response is not inside it");
            FuzzAssert.True((ocsp.ResponderName is null) != (ocsp.ResponderKeyHash is null), "An OCSP response does not identify its responder by its name or by its key");
            FuzzAssert.True(ocsp.Responses.TrueForAll(response => response.SerialNumber.Length > 0), "A single response has no serial number");
            FuzzAssert.True(ocsp.Responses.TrueForAll(response => (response.Status == OcspCertificateStatus.Revoked) == response.RevocationTime.HasValue), "Only a revoked certificate has a revocation time");
        }
    }

    private static IEnumerable<FuzzSeed> GetRevocationDataSeeds()
    {
        var now = new DateTimeOffset(2026, 1, 2, 3, 4, 5, TimeSpan.Zero);
        using var key = RSA.Create(2048);
        var request = new CertificateRequest("CN=Fuzz issuer", key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        request.CertificateExtensions.Add(new X509BasicConstraintsExtension(certificateAuthority: true, hasPathLengthConstraint: false, 0, critical: true));
        request.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.CrlSign | X509KeyUsageFlags.KeyCertSign, critical: true));
        request.CertificateExtensions.Add(new X509SubjectKeyIdentifierExtension(request.PublicKey, critical: false));
        using var issuer = request.CreateSelfSigned(now.AddDays(-1), now.AddYears(1));

        yield return new FuzzSeed("crl-empty", new CertificateRevocationListBuilder().Build(issuer, BigInteger.One, now.AddDays(7), HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1, now));
        var builder = new CertificateRevocationListBuilder();
        builder.AddEntry([0x01, 0x02], now.AddHours(-1), X509RevocationReason.KeyCompromise);
        builder.AddEntry([0x7F], now.AddDays(-2));
        yield return new FuzzSeed("crl-revoked", builder.Build(issuer, new BigInteger(2), now.AddDays(7), HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1, now));
        yield return new FuzzSeed("ocsp-good", CreateOcspResponse(issuer, key, now, revoked: false));
        yield return new FuzzSeed("ocsp-revoked", CreateOcspResponse(issuer, key, now, revoked: true));
        yield return new FuzzSeed("ocsp-unauthorized", (byte[])[0x30, 0x03, 0x0A, 0x01, 0x06]);
    }

    /// <summary>A successful basic OCSP response (RFC 6960, 4.2.1) of one certificate, signed by its issuer.</summary>
    private static byte[] CreateOcspResponse(X509Certificate2 issuer, RSA key, DateTimeOffset now, bool revoked)
    {
        var responseData = new AsnWriter(AsnEncodingRules.DER);
        using (responseData.PushSequence())
        {
            using (responseData.PushSequence(new Asn1Tag(TagClass.ContextSpecific, 1, isConstructed: true)))
            {
                responseData.WriteEncodedValue(issuer.SubjectName.RawData);
            }

            responseData.WriteGeneralizedTime(now, omitFractionalSeconds: true);
            using (responseData.PushSequence())
            using (responseData.PushSequence())
            {
                using (responseData.PushSequence())
                {
                    using (responseData.PushSequence())
                    {
                        responseData.WriteObjectIdentifier("2.16.840.1.101.3.4.2.1");
                    }

                    responseData.WriteOctetString(SHA256.HashData(issuer.SubjectName.RawData));
                    responseData.WriteOctetString(SHA256.HashData(issuer.PublicKey.EncodedKeyValue.RawData));
                    responseData.WriteInteger(258);
                }

                if (revoked)
                {
                    using (responseData.PushSequence(new Asn1Tag(TagClass.ContextSpecific, 1, isConstructed: true)))
                    {
                        responseData.WriteGeneralizedTime(now.AddHours(-1), omitFractionalSeconds: true);
                    }
                }
                else
                {
                    responseData.WriteNull(new Asn1Tag(TagClass.ContextSpecific, 0));
                }

                responseData.WriteGeneralizedTime(now, omitFractionalSeconds: true);
                using (responseData.PushSequence(new Asn1Tag(TagClass.ContextSpecific, 0, isConstructed: true)))
                {
                    responseData.WriteGeneralizedTime(now.AddDays(7), omitFractionalSeconds: true);
                }
            }
        }

        var tbs = responseData.Encode();
        var basic = new AsnWriter(AsnEncodingRules.DER);
        using (basic.PushSequence())
        {
            basic.WriteEncodedValue(tbs);
            using (basic.PushSequence())
            {
                basic.WriteObjectIdentifier("1.2.840.113549.1.1.11");
                basic.WriteNull();
            }

            basic.WriteBitString(key.SignData(tbs, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1));
            using (basic.PushSequence(new Asn1Tag(TagClass.ContextSpecific, 0, isConstructed: true)))
            using (basic.PushSequence())
            {
                basic.WriteEncodedValue(issuer.RawData);
            }
        }

        var response = new AsnWriter(AsnEncodingRules.DER);
        using (response.PushSequence())
        {
            response.WriteEncodedValue([0x0A, 0x01, 0x00]); // successful
            using (response.PushSequence(new Asn1Tag(TagClass.ContextSpecific, 0, isConstructed: true)))
            using (response.PushSequence())
            {
                response.WriteObjectIdentifier("1.3.6.1.5.5.7.48.1.1");
                response.WriteOctetString(basic.Encode());
            }
        }

        return response.Encode();
    }

    /// <summary>
    /// The input is the state of a prepared signature: <see cref="PdfPreparedSignature.Import"/> only throws
    /// <see cref="ArgumentException"/>, and the state it exports is read back to the same state.
    /// </summary>
    private static void PreparedSignature(ReadOnlySpan<byte> data)
    {
        PdfPreparedSignature prepared;
        try
        {
            prepared = PdfPreparedSignature.Import(data);
        }
        catch (ArgumentException)
        {
            return;
        }

        var exported = prepared.Export();
        var again = PdfPreparedSignature.Import(exported);
        FuzzAssert.True(again.Export().AsSpan().SequenceEqual(exported), "The state of a prepared signature changes when it is read back");
        FuzzAssert.True(again.Request.Data.Span.SequenceEqual(prepared.Request.Data.Span), "The data to sign changes when the state is read back");
    }

    private static IEnumerable<FuzzSeed> GetPreparedSignatureSeeds()
    {
        var now = new DateTimeOffset(2026, 1, 2, 3, 4, 5, TimeSpan.Zero);
        var document = new PdfDocument();
        document.Pages.Add(PdfSize.A4);
        var file = document.ToByteArray();

        using var rsa = RSA.Create(2048);
        using var rsaCertificate = new CertificateRequest("CN=Fuzz signer", rsa, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1).CreateSelfSigned(now.AddDays(-1), now.AddYears(1));
        var options = new PdfSignatureOptions(rsaCertificate) { SigningTime = now, TimestampAuthority = new Uri("http://tsa.example/"), ContinueWithoutTimestamp = true };
        yield return new FuzzSeed("rsa", PdfSigner.PrepareSignature(PdfDocument.Open(file), options).Export());

        using var ecdsa = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        using var ecdsaCertificate = new CertificateRequest("CN=Fuzz signer", ecdsa, HashAlgorithmName.SHA256).CreateSelfSigned(now.AddDays(-1), now.AddYears(1));
        yield return new FuzzSeed("ecdsa", PdfSigner.PrepareSignature(PdfDocument.Open(file), new PdfSignatureOptions(ecdsaCertificate) { SigningTime = now, ReservedSize = 512 }).Export());
    }
}
