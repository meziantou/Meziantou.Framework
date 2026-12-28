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
    private static byte[][] RevocationTokens =>
    FuzzDictionary.Binary([
        FuzzDictionary.Bytes(0x30, 0x82), FuzzDictionary.Bytes(0x30, 0x81), FuzzDictionary.Bytes(0x02, 0x01, 0x01), FuzzDictionary.Bytes(0x05, 0x00),
        FuzzDictionary.Bytes(0x17, 0x0D), FuzzDictionary.Bytes(0x18, 0x0F), FuzzDictionary.Bytes(0x03, 0x82), FuzzDictionary.Bytes(0x04, 0x14), FuzzDictionary.Bytes(0x04, 0x20),
        FuzzDictionary.Bytes(0x0A, 0x01, 0x00), FuzzDictionary.Bytes(0x0A, 0x01, 0x01), FuzzDictionary.Bytes(0x80, 0x00), FuzzDictionary.Bytes(0x82, 0x00),
        FuzzDictionary.Bytes(0xA0, 0x03, 0x02, 0x01, 0x01), FuzzDictionary.Bytes(0xA0), FuzzDictionary.Bytes(0xA1), FuzzDictionary.Bytes(0xA2),
        FuzzDictionary.Bytes(0x06, 0x09, 0x2B, 0x06, 0x01, 0x05, 0x05, 0x07, 0x30, 0x01, 0x01), // id-pkix-ocsp-basic
        FuzzDictionary.Bytes(0x06, 0x05, 0x2B, 0x0E, 0x03, 0x02, 0x1A), // SHA-1
        FuzzDictionary.Bytes(0x06, 0x03, 0x55, 0x1D, 0x15), FuzzDictionary.Bytes(0x06, 0x03, 0x55, 0x1D, 0x1B), FuzzDictionary.Bytes(0x06, 0x03, 0x55, 0x1D, 0x1C), // the extensions of the lists and of their entries
        FuzzDictionary.Bytes(0x06, 0x03, 0x55, 0x1D, 0x1D), FuzzDictionary.Bytes(0x06, 0x03, 0x55, 0x1D, 0x3C), FuzzDictionary.Bytes(0x01, 0x01, 0xFF),
        FuzzDictionary.Bytes(0x06, 0x09, 0x2B, 0x06, 0x01, 0x05, 0x05, 0x07, 0x30, 0x01, 0x06), // id-pkix-ocsp-archive-cutoff
        FuzzDictionary.Bytes(0x06, 0x09, 0x2A, 0x86, 0x48, 0x86, 0xF7, 0x0D, 0x01, 0x01, 0x0B), // sha256WithRSAEncryption
        FuzzDictionary.Bytes(0x06, 0x08, 0x2A, 0x86, 0x48, 0xCE, 0x3D, 0x04, 0x03, 0x02), // ecdsa-with-SHA256
    ]);

    private static byte[][] PreparedSignatureTokens =>
    FuzzDictionary.Binary([
        FuzzDictionary.Bytes(0x30, 0x82), FuzzDictionary.Bytes(0x30, 0x00), FuzzDictionary.Bytes(0x02, 0x01, 0x01), FuzzDictionary.Bytes(0x04, 0x82),
        FuzzDictionary.Bytes(0x0A, 0x01, 0x00), FuzzDictionary.Bytes(0x0A, 0x01, 0x02), FuzzDictionary.Bytes(0x01, 0x01, 0xFF), FuzzDictionary.Bytes(0x01, 0x01, 0x00),
        FuzzDictionary.Bytes(0x0C, 0x14), FuzzDictionary.Bytes("http://tsa.example/"u8), FuzzDictionary.Bytes("<0000"u8), FuzzDictionary.Bytes("00>"u8),
        FuzzDictionary.Bytes(0x06, 0x09, 0x60, 0x86, 0x48, 0x01, 0x65, 0x03, 0x04, 0x02, 0x01), // SHA-256
    ]);

    /// <summary>
    /// The input is a revocation list or an OCSP response, as the verifier reads them from a document: the readers do not
    /// throw, and what they read is inside the input.
    /// </summary>
    [FuzzTarget("pdf-revocation-data")]
    [FuzzSeedSource(nameof(GetRevocationDataSeeds))]
    [FuzzDictionary(nameof(RevocationTokens))]
    internal static void RevocationData(ReadOnlySpan<byte> data)
    {
        var input = data.ToArray();
        if (CertificateRevocationListData.TryRead(input) is { } crl)
        {
            FuzzAssert.True(crl.SignedData.Length > 0 && crl.SignedData.Length < input.Length, "The signed part of a revocation list is not inside it");
            FuzzAssert.True(crl.Issuer.Length > 0, "A revocation list has no issuer");
            FuzzAssert.True(crl.RevokedCertificates.TrueForAll(entry => entry.SerialNumber.Length > 0), "A revoked certificate has no serial number");
            if (crl.RevokedCertificates is [var (serialNumber, revocationDate), ..] && revocationDate > DateTimeOffset.MinValue.AddDays(1))
            {
                FuzzAssert.True(crl.GetStatus(serialNumber, revocationDate) == PdfRevocationStatus.Revoked, "A certificate is not revoked at the time of its revocation");
                FuzzAssert.True(crl.GetStatus(serialNumber, revocationDate.AddSeconds(-1)) == PdfRevocationStatus.Good, "A certificate is revoked before its revocation");
            }

            // The serial number of the certificate is not the one of a seed: the list says that it is good, or nothing
            var certificate = RevocationCertificate.Value;
            var now = crl.ThisUpdate;
            var status = crl.GetStatus(certificate, now, now);
            if (!crl.RevokedCertificates.Exists(entry => entry.SerialNumber.AsSpan().SequenceEqual(certificate.SerialNumberBytes.Span)))
            {
                FuzzAssert.True(status == PdfRevocationStatus.Unknown || (status == PdfRevocationStatus.Good && crl.IsComplete && crl.IsAbout(certificate)), "A list that is not about a certificate says that it is good");
            }
        }

        if (OcspResponseData.TryRead(input) is { } ocsp)
        {
            FuzzAssert.True(ocsp.SignedData.Length > 0 && ocsp.SignedData.Length < input.Length, "The signed part of an OCSP response is not inside it");
            FuzzAssert.True((ocsp.ResponderName is null) != (ocsp.ResponderKeyHash is null), "An OCSP response does not identify its responder by its name or by its key");
            FuzzAssert.True(ocsp.Responses.TrueForAll(response => response.SerialNumber.Length > 0), "A single response has no serial number");
            FuzzAssert.True(ocsp.Responses.TrueForAll(response => (response.Status == OcspCertificateStatus.Revoked) == response.RevocationTime.HasValue), "Only a revoked certificate has a revocation time");
            FuzzAssert.True(ocsp.Responses.TrueForAll(response => response.RevocationTime is not { } time || response.GetStatus(time) == PdfRevocationStatus.Revoked), "A certificate is not revoked at the time of its revocation");
            FuzzAssert.True(ocsp.Responses.TrueForAll(response => response.Status != OcspCertificateStatus.Unknown || response.GetStatus(response.ThisUpdate) == PdfRevocationStatus.Unknown), "The responder does not know the certificate, and its status is known");
            FuzzAssert.True(ocsp.Responses.TrueForAll(response => !response.HasUnknownCriticalExtension || response.GetStatus(RevocationCertificate.Value, response.ThisUpdate, response.ThisUpdate) != PdfRevocationStatus.Good), "A response with an unknown critical extension says that a certificate is good");
        }
    }

    private static IEnumerable<(string Name, byte[] Data)> GetRevocationDataSeeds()
    {
        var now = new DateTimeOffset(2026, 1, 2, 3, 4, 5, TimeSpan.Zero);
        using var key = RSA.Create(2048);
        var request = new CertificateRequest("CN=Fuzz issuer", key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        request.CertificateExtensions.Add(new X509BasicConstraintsExtension(certificateAuthority: true, hasPathLengthConstraint: false, 0, critical: true));
        request.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.CrlSign | X509KeyUsageFlags.KeyCertSign, critical: true));
        request.CertificateExtensions.Add(new X509SubjectKeyIdentifierExtension(request.PublicKey, critical: false));
        using var issuer = request.CreateSelfSigned(now.AddDays(-1), now.AddYears(1));

        yield return ("crl-empty", new CertificateRevocationListBuilder().Build(issuer, BigInteger.One, now.AddDays(7), HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1, now));
        var builder = new CertificateRevocationListBuilder();
        builder.AddEntry([0x01, 0x02], now.AddHours(-1), X509RevocationReason.KeyCompromise);
        builder.AddEntry([0x7F], now.AddDays(-2));
        yield return ("crl-revoked", builder.Build(issuer, new BigInteger(2), now.AddDays(7), HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1, now));
        var tag = new Asn1Tag(TagClass.ContextSpecific, 0, isConstructed: true);
        yield return ("crl-distribution-point", CreateRevocationList(issuer, key, now, [("2.5.29.28", CreateValue(writer =>
        {
            using (writer.PushSequence())
            {
                using (writer.PushSequence(tag))
                using (writer.PushSequence(tag))
                {
                    writer.WriteCharacterString(UniversalTagNumber.IA5String, "http://pki.example/a.crl", new Asn1Tag(TagClass.ContextSpecific, 6));
                }

                writer.WriteBoolean(value: true, new Asn1Tag(TagClass.ContextSpecific, 1));
            }
        }))]));
        yield return ("crl-relative-distribution-point", CreateRevocationList(issuer, key, now, [("2.5.29.28", CreateValue(writer =>
        {
            using (writer.PushSequence())
            using (writer.PushSequence(tag))
            using (writer.PushSetOf(new Asn1Tag(TagClass.ContextSpecific, 1, isConstructed: true)))
            using (writer.PushSequence())
            {
                writer.WriteObjectIdentifier("2.5.4.3");
                writer.WriteCharacterString(UniversalTagNumber.UTF8String, "a");
            }
        }))]));
        yield return ("crl-delta", CreateRevocationList(issuer, key, now, [("2.5.29.27", [0x02, 0x01, 0x01])]));
        yield return ("crl-expired-certificates", CreateRevocationList(issuer, key, now, [("2.5.29.60", CreateValue(writer => writer.WriteGeneralizedTime(now.AddYears(-1), omitFractionalSeconds: true))), ("1.2.3.4", [0x05, 0x00])]));
        yield return ("ocsp-good", CreateOcspResponse(issuer, key, now, revoked: false));
        yield return ("ocsp-revoked", CreateOcspResponse(issuer, key, now, revoked: true));
        yield return ("ocsp-unauthorized", [0x30, 0x03, 0x0A, 0x01, 0x06]);
    }

    /// <summary>A certificate with a distribution point, for the revocation data to be about.</summary>
    private static readonly Lazy<X509Certificate2> RevocationCertificate = new(() =>
    {
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var request = new CertificateRequest("CN=Fuzz certificate", key, HashAlgorithmName.SHA256);
        request.CertificateExtensions.Add(CertificateRevocationListBuilder.BuildCrlDistributionPointExtension(["http://pki.example/a.crl"]));
        return request.CreateSelfSigned(new DateTimeOffset(2025, 1, 2, 3, 4, 5, TimeSpan.Zero), new DateTimeOffset(2027, 1, 2, 3, 4, 5, TimeSpan.Zero));
    });

    private static byte[] CreateValue(Action<AsnWriter> write)
    {
        var writer = new AsnWriter(AsnEncodingRules.DER);
        write(writer);
        return writer.Encode();
    }

    /// <summary>A revocation list with critical extensions (RFC 5280, 5.2) and one entry with a reason, signed by its issuer.</summary>
    private static byte[] CreateRevocationList(X509Certificate2 issuer, RSA key, DateTimeOffset now, (string Id, byte[] Value)[] extensions)
    {
        var tbs = CreateValue(writer =>
        {
            using (writer.PushSequence())
            {
                writer.WriteInteger(1);
                WriteAlgorithm(writer);
                writer.WriteEncodedValue(issuer.SubjectName.RawData);
                writer.WriteUtcTime(now);
                writer.WriteUtcTime(now.AddDays(7));
                using (writer.PushSequence())
                using (writer.PushSequence())
                {
                    writer.WriteInteger(258);
                    writer.WriteUtcTime(now.AddHours(-1));
                    WriteExtensions(writer, [("2.5.29.21", [0x0A, 0x01, 0x08])]);
                }

                using (writer.PushSequence(new Asn1Tag(TagClass.ContextSpecific, 0, isConstructed: true)))
                {
                    WriteExtensions(writer, extensions);
                }
            }
        });

        return CreateValue(writer =>
        {
            using (writer.PushSequence())
            {
                writer.WriteEncodedValue(tbs);
                WriteAlgorithm(writer);
                writer.WriteBitString(key.SignData(tbs, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1));
            }
        });

        static void WriteAlgorithm(AsnWriter writer)
        {
            using (writer.PushSequence())
            {
                writer.WriteObjectIdentifier("1.2.840.113549.1.1.11");
                writer.WriteNull();
            }
        }

        static void WriteExtensions(AsnWriter writer, (string Id, byte[] Value)[] extensions)
        {
            using (writer.PushSequence())
            {
                foreach (var (id, value) in extensions)
                {
                    using (writer.PushSequence())
                    {
                        writer.WriteObjectIdentifier(id);
                        writer.WriteBoolean(value: true);
                        writer.WriteOctetString(value);
                    }
                }
            }
        }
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
    [FuzzTarget("pdf-prepared-signature", MaxLength = 64 * 1024)]
    [FuzzSeedSource(nameof(GetPreparedSignatureSeeds))]
    [FuzzDictionary(nameof(PreparedSignatureTokens))]
    internal static void PreparedSignature(ReadOnlySpan<byte> data)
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

    private static IEnumerable<(string Name, byte[] Data)> GetPreparedSignatureSeeds()
    {
        var now = new DateTimeOffset(2026, 1, 2, 3, 4, 5, TimeSpan.Zero);
        var document = new PdfDocument();
        document.Pages.Add(PdfSize.A4);
        var file = document.ToByteArray();

        using var rsa = RSA.Create(2048);
        using var rsaCertificate = new CertificateRequest("CN=Fuzz signer", rsa, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1).CreateSelfSigned(now.AddDays(-1), now.AddYears(1));
        var options = new PdfSignatureOptions(rsaCertificate) { SigningTime = now, TimestampAuthority = new Uri("http://tsa.example/"), ContinueWithoutTimestamp = true };
        yield return ("rsa", PdfSigner.PrepareSignature(PdfDocument.Open(file), options).Export());

        using var ecdsa = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        using var ecdsaCertificate = new CertificateRequest("CN=Fuzz signer", ecdsa, HashAlgorithmName.SHA256).CreateSelfSigned(now.AddDays(-1), now.AddYears(1));
        yield return ("ecdsa", PdfSigner.PrepareSignature(PdfDocument.Open(file), new PdfSignatureOptions(ecdsaCertificate) { SigningTime = now, ReservedSize = 512 }).Export());
    }
}
