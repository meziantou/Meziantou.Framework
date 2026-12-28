using System.Formats.Asn1;
using System.Net;
using System.Security.Cryptography;
using System.Security.Cryptography.Pkcs;
using System.Security.Cryptography.X509Certificates;
using Meziantou.Framework.Pdf.Signing;

namespace Meziantou.Framework.Pdf.Tests;

/// <summary>An RFC 3161 time stamp authority that answers the requests of an <see cref="HttpClient"/> in memory, with a certificate of the tests.</summary>
internal sealed class TestTimestampAuthority : HttpMessageHandler
{
    public TestTimestampAuthority(DateTimeOffset time, string purpose = "1.3.6.1.5.5.7.3.8")
    {
        Time = time;
        using var key = RSA.Create(2048);
        var request = new CertificateRequest("CN=Test time stamp authority", key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        request.CertificateExtensions.Add(new X509EnhancedKeyUsageExtension([new Oid(purpose)], critical: true));
        Certificate = request.CreateSelfSigned(time.AddDays(-1), time.AddYears(1));
    }

    public DateTimeOffset Time { get; }

    public X509Certificate2 Certificate { get; }

    public int RequestCount { get; private set; }

    /// <summary>Gets the digest algorithm of the signature of the tokens.</summary>
    public string SignatureDigestAlgorithm { get; init; } = "2.16.840.1.101.3.4.2.1";

    /// <summary>Gets the addresses that answer with an HTTP error.</summary>
    public HashSet<Uri> FailingAuthorities { get; } = [];

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        RequestCount++;
        if (FailingAuthorities.Contains(request.RequestUri!))
            return new HttpResponseMessage(HttpStatusCode.ServiceUnavailable);

        var body = await request.Content!.ReadAsByteArrayAsync(cancellationToken);
        if (!Rfc3161TimestampRequest.TryDecode(body, out var timestampRequest, out _))
            return new HttpResponseMessage(HttpStatusCode.BadRequest);

        // TimeStampResp: the status granted, and the token
        var token = CreateToken(timestampRequest);
        var writer = new AsnWriter(AsnEncodingRules.DER);
        using (writer.PushSequence())
        {
            using (writer.PushSequence())
            {
                writer.WriteInteger(0);
            }

            writer.WriteEncodedValue(token);
        }

        return new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(writer.Encode()) };
    }

    /// <summary>Creates the token of a request: its TSTInfo, signed with the certificate of the authority and its ESS signing certificate.</summary>
    public byte[] CreateToken(Rfc3161TimestampRequest timestampRequest)
    {
        var info = new Rfc3161TimestampTokenInfo(new Oid("1.2.3.4"), timestampRequest.HashAlgorithmId, timestampRequest.GetMessageHash(), BitConverter.GetBytes(RequestCount + 1), Time, nonce: timestampRequest.GetNonce());
        var cms = new SignedCms(new ContentInfo(new Oid("1.2.840.113549.1.9.16.1.4"), info.Encode()));
        var signer = new CmsSigner(Certificate) { IncludeOption = X509IncludeOption.EndCertOnly, DigestAlgorithm = new Oid(SignatureDigestAlgorithm) };
        signer.SignedAttributes.Add(new AsnEncodedData("1.2.840.113549.1.9.16.2.47", EncodeSigningCertificateV2(Certificate)));
        cms.ComputeSignature(signer, silent: true);
        return cms.Encode();
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            Certificate.Dispose();
        }

        base.Dispose(disposing);
    }

    private static byte[] EncodeSigningCertificateV2(X509Certificate2 certificate)
    {
        var writer = new AsnWriter(AsnEncodingRules.DER);
        using (writer.PushSequence())
        {
            using (writer.PushSequence())
            {
                using (writer.PushSequence())
                {
                    writer.WriteOctetString(SHA256.HashData(certificate.RawData));
                }
            }
        }

        return writer.Encode();
    }
}
