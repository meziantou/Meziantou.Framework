using System.Formats.Asn1;
using System.Net;
using System.Numerics;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;

namespace Meziantou.Framework.Pdf.Tests;

/// <summary>
/// A certificate authority of the tests that answers the requests of an <see cref="HttpClient"/> in memory: a root, an
/// intermediate authority, a signer, a delegated OCSP responder (RFC 6960) and the revocation lists of both authorities.
/// </summary>
internal sealed class TestCertificateAuthority : HttpMessageHandler
{
    public static readonly Uri IntermediateUri = new("http://pki.example.com/intermediate.cer");
    public static readonly Uri OcspUri = new("http://pki.example.com/ocsp");
    public static readonly Uri RootCrlUri = new("http://pki.example.com/root.crl");
    public static readonly Uri IntermediateCrlUri = new("http://pki.example.com/intermediate.crl");

    private readonly RSA _rootKey = RSA.Create(2048);
    private readonly RSA _intermediateKey = RSA.Create(2048);
    private readonly RSA _responderKey = RSA.Create(2048);
    private readonly X509Certificate2 _rootWithKey;
    private readonly X509Certificate2 _intermediateWithKey;

    public TestCertificateAuthority(bool hasMalformedResponderUsage = false)
    {
        var now = DateTimeOffset.UtcNow;
        var notBefore = now.AddDays(-1);
        var notAfter = now.AddYears(1);

        var rootRequest = new CertificateRequest("CN=Test root, O=Meziantou", _rootKey, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        AddAuthorityExtensions(rootRequest);
        _rootWithKey = rootRequest.CreateSelfSigned(notBefore, notAfter);
        Root = X509CertificateLoader.LoadCertificate(_rootWithKey.RawData);

        var intermediateRequest = new CertificateRequest("CN=Test intermediate, O=Meziantou", _intermediateKey, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        AddAuthorityExtensions(intermediateRequest);
        intermediateRequest.CertificateExtensions.Add(X509AuthorityKeyIdentifierExtension.CreateFromCertificate(_rootWithKey, includeKeyIdentifier: true, includeIssuerAndSerial: false));
        intermediateRequest.CertificateExtensions.Add(CertificateRevocationListBuilder.BuildCrlDistributionPointExtension([RootCrlUri.AbsoluteUri]));
        Intermediate = intermediateRequest.Create(_rootWithKey, notBefore, notAfter, [2]);
        _intermediateWithKey = Intermediate.CopyWithPrivateKey(_intermediateKey);

        var responderRequest = new CertificateRequest("CN=Test OCSP responder, O=Meziantou", _responderKey, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        responderRequest.CertificateExtensions.Add(hasMalformedResponderUsage ? new X509Extension("2.5.29.37", [0x04, 0x01, 0x00], critical: false) : new X509EnhancedKeyUsageExtension([new Oid("1.3.6.1.5.5.7.3.9")], critical: true));
        Responder = responderRequest.Create(_intermediateWithKey, notBefore, notAfter, [3]);

        Signer = CreateSigner("CN=Test signer, O=Meziantou", 4, [OcspUri.AbsoluteUri], [IntermediateCrlUri.AbsoluteUri]);

        RootCrl = new CertificateRevocationListBuilder().Build(_rootWithKey, BigInteger.One, now.AddDays(7), HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1, now);
        IntermediateCrl = new CertificateRevocationListBuilder().Build(_intermediateWithKey, BigInteger.One, now.AddDays(7), HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1, now);

        // The signer was revoked an hour ago
        RevocationTime = now.AddHours(-1);
        var revokedBuilder = new CertificateRevocationListBuilder();
        revokedBuilder.AddEntry(Signer.SerialNumberBytes.Span, RevocationTime, X509RevocationReason.KeyCompromise);
        IntermediateCrlWithRevokedSigner = revokedBuilder.Build(_intermediateWithKey, new BigInteger(2), now.AddDays(7), HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1, now);
    }

    public X509Certificate2 Root { get; }

    public X509Certificate2 Intermediate { get; }

    public X509Certificate2 Responder { get; }

    /// <summary>Gets the signer, with its private key.</summary>
    public X509Certificate2 Signer { get; }

    public byte[] RootCrl { get; }

    /// <summary>Gets or sets the revocation list of the intermediate authority.</summary>
    public byte[] IntermediateCrl { get; set; }

    /// <summary>Gets the revocation list of the intermediate authority that revokes the signer at <see cref="RevocationTime"/>.</summary>
    public byte[] IntermediateCrlWithRevokedSigner { get; }

    /// <summary>Gets the time the signer is revoked at when <see cref="SignerRevoked"/> is set.</summary>
    public DateTimeOffset RevocationTime { get; }

    /// <summary>Gets or sets a value indicating whether the OCSP responses and the revocation list of the intermediate authority revoke the signer.</summary>
    public bool SignerRevoked { get; set; }

    /// <summary>Gets or sets a value indicating whether the responder answers with an HTTP error.</summary>
    public bool FailOcsp { get; set; }

    /// <summary>Gets or sets a value indicating whether the revocation lists are answered with an HTTP error.</summary>
    public bool FailCrls { get; set; }

    /// <summary>Gets or sets the time the OCSP responses are produced at, valid for <see cref="OcspValidity"/>; <see langword="null"/> for the current time.</summary>
    public DateTimeOffset? OcspTime { get; set; }

    public TimeSpan OcspValidity { get; set; } = TimeSpan.FromDays(7);

    /// <summary>Gets the requests, as the method and the address.</summary>
    public List<string> Requests { get; } = [];

    /// <summary>Gets the <c>CertID</c> of the last OCSP request.</summary>
    public (string HashAlgorithm, byte[] IssuerNameHash, byte[] IssuerKeyHash, byte[] SerialNumber)? LastOcspCertificateId { get; private set; }

    /// <summary>Creates a signer of the intermediate authority, with its private key. It has no key usage extension for <see cref="X509KeyUsageFlags.None"/>, and no extended one without purposes.</summary>
    public X509Certificate2 CreateSigner(string name, byte serialNumber, string[] ocspAddresses, string[] crlAddresses, X509KeyUsageFlags keyUsages = X509KeyUsageFlags.DigitalSignature | X509KeyUsageFlags.NonRepudiation, string[]? purposes = null)
    {
        using var key = RSA.Create(2048);
        var request = new CertificateRequest(name, key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        if (keyUsages != X509KeyUsageFlags.None)
        {
            request.CertificateExtensions.Add(new X509KeyUsageExtension(keyUsages, critical: true));
        }

        if (purposes is not null)
        {
            var oids = new OidCollection();
            foreach (var purpose in purposes)
            {
                oids.Add(new Oid(purpose));
            }

            request.CertificateExtensions.Add(new X509EnhancedKeyUsageExtension(oids, critical: false));
        }

        request.CertificateExtensions.Add(X509AuthorityKeyIdentifierExtension.CreateFromCertificate(Intermediate, includeKeyIdentifier: true, includeIssuerAndSerial: false));
        request.CertificateExtensions.Add(new X509AuthorityInformationAccessExtension(ocspAddresses, [IntermediateUri.AbsoluteUri]));
        request.CertificateExtensions.Add(CertificateRevocationListBuilder.BuildCrlDistributionPointExtension(crlAddresses));
        using var certificate = request.Create(_intermediateWithKey, new DateTimeOffset(Intermediate.NotBefore), new DateTimeOffset(Intermediate.NotAfter), [serialNumber]);
        return certificate.CopyWithPrivateKey(key);
    }

    /// <summary>Creates a revocation list of the intermediate authority.</summary>
    public byte[] CreateIntermediateCrl(DateTimeOffset thisUpdate, DateTimeOffset nextUpdate, params X509Certificate2[] revoked)
    {
        var builder = new CertificateRevocationListBuilder();
        foreach (var certificate in revoked)
        {
            builder.AddEntry(certificate.SerialNumberBytes.Span, RevocationTime, X509RevocationReason.KeyCompromise);
        }

        return builder.Build(_intermediateWithKey, new BigInteger(3), nextUpdate, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1, thisUpdate);
    }

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var uri = request.RequestUri!;
        Requests.Add(request.Method.Method + " " + uri.AbsoluteUri);
        if (request.Method == HttpMethod.Post && uri == OcspUri)
        {
            if (FailOcsp)
                return new HttpResponseMessage(HttpStatusCode.InternalServerError);

            return Ok(CreateOcspResponse(await request.Content!.ReadAsByteArrayAsync(cancellationToken)));
        }

        if (request.Method == HttpMethod.Get)
        {
            if (uri == IntermediateUri)
                return Ok(Intermediate.RawData);

            if (uri == RootCrlUri || uri == IntermediateCrlUri)
                return FailCrls ? new HttpResponseMessage(HttpStatusCode.NotFound) : Ok(uri == RootCrlUri ? RootCrl : SignerRevoked ? IntermediateCrlWithRevokedSigner : IntermediateCrl);
        }

        return new HttpResponseMessage(HttpStatusCode.NotFound);

        static HttpResponseMessage Ok(byte[] data) => new(HttpStatusCode.OK) { Content = new ByteArrayContent(data) };
    }

    /// <summary>
    /// A successful basic OCSP response (RFC 6960, 4.2.1) that the certificate of the request is good, or revoked when it
    /// is the signer and <see cref="SignerRevoked"/> is set, signed by the delegated responder, valid for a week.
    /// </summary>
    private byte[] CreateOcspResponse(byte[] request)
    {
        // OCSPRequest > TBSRequest > requestList > Request > reqCert
        var tbsRequest = new AsnReader(request, AsnEncodingRules.DER).ReadSequence().ReadSequence();
        var certificateId = tbsRequest.ReadSequence().ReadSequence().ReadEncodedValue().ToArray();
        var reader = new AsnReader(certificateId, AsnEncodingRules.DER).ReadSequence();
        var algorithm = reader.ReadSequence().ReadObjectIdentifier();
        LastOcspCertificateId = (algorithm, reader.ReadOctetString(), reader.ReadOctetString(), reader.ReadIntegerBytes().ToArray());

        var now = OcspTime ?? DateTimeOffset.UtcNow;
        var responseData = new AsnWriter(AsnEncodingRules.DER);
        using (responseData.PushSequence())
        {
            using (responseData.PushSequence(new Asn1Tag(TagClass.ContextSpecific, 1, isConstructed: true)))
            {
                responseData.WriteEncodedValue(Responder.SubjectName.RawData);
            }

            responseData.WriteGeneralizedTime(now, omitFractionalSeconds: true);
            using (responseData.PushSequence())
            using (responseData.PushSequence())
            {
                responseData.WriteEncodedValue(certificateId);
                if (SignerRevoked && LastOcspCertificateId.Value.SerialNumber.AsSpan().SequenceEqual(Signer.SerialNumberBytes.Span))
                {
                    // revoked [1] IMPLICIT RevokedInfo { revocationTime, revocationReason [0] EXPLICIT keyCompromise }
                    using (responseData.PushSequence(new Asn1Tag(TagClass.ContextSpecific, 1, isConstructed: true)))
                    {
                        responseData.WriteGeneralizedTime(RevocationTime, omitFractionalSeconds: true);
                        using (responseData.PushSequence(new Asn1Tag(TagClass.ContextSpecific, 0, isConstructed: true)))
                        {
                            responseData.WriteEnumeratedValue(X509RevocationReason.KeyCompromise);
                        }
                    }
                }
                else
                {
                    responseData.WriteNull(new Asn1Tag(TagClass.ContextSpecific, 0));
                }

                responseData.WriteGeneralizedTime(now, omitFractionalSeconds: true);
                using (responseData.PushSequence(new Asn1Tag(TagClass.ContextSpecific, 0, isConstructed: true)))
                {
                    responseData.WriteGeneralizedTime(now + OcspValidity, omitFractionalSeconds: true);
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

            basic.WriteBitString(_responderKey.SignData(tbs, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1));
            using (basic.PushSequence(new Asn1Tag(TagClass.ContextSpecific, 0, isConstructed: true)))
            using (basic.PushSequence())
            {
                basic.WriteEncodedValue(Responder.RawData);
            }
        }

        var response = new AsnWriter(AsnEncodingRules.DER);
        using (response.PushSequence())
        {
            response.WriteEnumeratedValue(OcspResponseStatus.Successful);
            using (response.PushSequence(new Asn1Tag(TagClass.ContextSpecific, 0, isConstructed: true)))
            using (response.PushSequence())
            {
                response.WriteObjectIdentifier("1.3.6.1.5.5.7.48.1.1");
                response.WriteOctetString(basic.Encode());
            }
        }

        return response.Encode();
    }

    private static void AddAuthorityExtensions(CertificateRequest request)
    {
        request.CertificateExtensions.Add(new X509BasicConstraintsExtension(certificateAuthority: true, hasPathLengthConstraint: false, 0, critical: true));
        request.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.KeyCertSign | X509KeyUsageFlags.CrlSign, critical: true));
        request.CertificateExtensions.Add(new X509SubjectKeyIdentifierExtension(request.PublicKey, critical: false));
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            Root.Dispose();
            Intermediate.Dispose();
            Responder.Dispose();
            Signer.Dispose();
            _rootWithKey.Dispose();
            _intermediateWithKey.Dispose();
            _rootKey.Dispose();
            _intermediateKey.Dispose();
            _responderKey.Dispose();
        }

        base.Dispose(disposing);
    }

    private enum OcspResponseStatus
    {
        Successful = 0,
    }
}
