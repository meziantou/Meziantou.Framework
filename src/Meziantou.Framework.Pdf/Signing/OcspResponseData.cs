using System.Formats.Asn1;
using System.Security.Cryptography.X509Certificates;

namespace Meziantou.Framework.Pdf.Signing;

/// <summary>
/// A basic OCSP response (RFC 6960, 4.2.1), as read from a document: the responder, the single responses, the
/// certificates of the responder and what its signature covers.
/// </summary>
internal sealed class OcspResponseData
{
    private const string OcspBasicOid = "1.3.6.1.5.5.7.48.1.1";
    private const string NonceOid = "1.3.6.1.5.5.7.48.1.2";
    private const string CrlReferencesOid = "1.3.6.1.5.5.7.48.1.3";
    private const string ArchiveCutoffOid = "1.3.6.1.5.5.7.48.1.6";
    private const string ExtendedRevokeOid = "1.3.6.1.5.5.7.48.1.9";

    private static readonly Asn1Tag ExtensionsTag = new(TagClass.ContextSpecific, 1, isConstructed: true);

    private byte[]? _digest;

    private OcspResponseData()
    {
    }

    /// <summary>Gets the name of the responder, or <see langword="null"/> when it is identified by its key.</summary>
    public byte[]? ResponderName { get; private set; }

    /// <summary>Gets the SHA-1 digest of the public key of the responder, or <see langword="null"/> when it is identified by its name.</summary>
    public byte[]? ResponderKeyHash { get; private set; }

    public DateTimeOffset ProducedAt { get; private set; }

    public List<OcspSingleResponseData> Responses { get; } = [];

    public List<byte[]> Certificates { get; } = [];

    public ReadOnlyMemory<byte> SignedData { get; private set; }

    public string SignatureAlgorithm { get; private set; } = "";

    public ReadOnlyMemory<byte>? SignatureParameters { get; private set; }

    public byte[] Signature { get; private set; } = [];

    /// <summary>Whether the key of a certificate signed the response.</summary>
    public bool IsSignedBy(X509Certificate2 responder) => X509Signature.Verify(SignatureAlgorithm, SignatureParameters, responder, SignedData.Span, Signature, ref _digest);

    /// <summary>Reads a successful basic OCSP response; <see langword="null"/> when the data is not one.</summary>
    public static OcspResponseData? TryRead(ReadOnlyMemory<byte> data)
    {
        try
        {
            // OCSPResponse ::= SEQUENCE { responseStatus ENUMERATED, responseBytes [0] EXPLICIT ResponseBytes OPTIONAL }
            var outer = new AsnReader(data, AsnEncodingRules.DER);
            var response = outer.ReadSequence();
            if (response.ReadEnumeratedBytes().Span is not [0] || !response.HasData)
                return null;

            var responseBytes = response.ReadSequence(new Asn1Tag(TagClass.ContextSpecific, 0)).ReadSequence();
            if (responseBytes.ReadObjectIdentifier() != OcspBasicOid)
                return null;

            // BasicOCSPResponse ::= SEQUENCE { tbsResponseData, signatureAlgorithm, signature BIT STRING, certs [0] EXPLICIT SEQUENCE OF Certificate OPTIONAL }
            var basicReader = new AsnReader(responseBytes.ReadOctetString(), AsnEncodingRules.DER);
            var basic = basicReader.ReadSequence();
            var result = new OcspResponseData { SignedData = basic.PeekEncodedValue().ToArray() };
            var tbs = basic.ReadSequence();
            (result.SignatureAlgorithm, result.SignatureParameters) = RevocationReader.ReadAlgorithm(basic);
            result.Signature = RevocationReader.ReadSignature(basic);
            if (basic.HasData && basic.PeekTag().HasSameClassAndValue(new Asn1Tag(TagClass.ContextSpecific, 0)))
            {
                var certificates = basic.ReadSequence(new Asn1Tag(TagClass.ContextSpecific, 0)).ReadSequence();
                while (certificates.HasData)
                {
                    result.Certificates.Add(certificates.ReadEncodedValue().ToArray());
                }
            }

            // ResponseData ::= SEQUENCE { version [0] EXPLICIT DEFAULT v1, responderID, producedAt, responses, responseExtensions [1] EXPLICIT OPTIONAL }
            if (tbs.PeekTag().HasSameClassAndValue(new Asn1Tag(TagClass.ContextSpecific, 0)))
            {
                tbs.ReadEncodedValue();
            }

            // ResponderID ::= CHOICE { byName [1] EXPLICIT Name, byKey [2] EXPLICIT KeyHash }
            var responderTag = tbs.PeekTag();
            if (responderTag.HasSameClassAndValue(new Asn1Tag(TagClass.ContextSpecific, 1)))
            {
                result.ResponderName = tbs.ReadSequence(new Asn1Tag(TagClass.ContextSpecific, 1)).ReadEncodedValue().ToArray();
            }
            else
            {
                result.ResponderKeyHash = tbs.ReadSequence(new Asn1Tag(TagClass.ContextSpecific, 2)).ReadOctetString();
            }

            result.ProducedAt = tbs.ReadGeneralizedTime();
            var responses = tbs.ReadSequence();
            var hasUnknownExtension = tbs.HasData && !ReadExtensions(tbs, out _);
            while (responses.HasData)
            {
                result.Responses.Add(ReadSingleResponse(responses.ReadSequence(), hasUnknownExtension));
            }

            return result;
        }
        catch (AsnContentException)
        {
            return null;
        }
    }

    private static OcspSingleResponseData ReadSingleResponse(AsnReader response, bool hasUnknownExtension)
    {
        // CertID ::= SEQUENCE { hashAlgorithm, issuerNameHash OCTET STRING, issuerKeyHash OCTET STRING, serialNumber INTEGER }
        var certificateId = response.ReadSequence();
        var (algorithm, _) = RevocationReader.ReadAlgorithm(certificateId);
        var nameHash = certificateId.ReadOctetString();
        var keyHash = certificateId.ReadOctetString();
        var serialNumber = certificateId.ReadIntegerBytes().ToArray();

        // CertStatus ::= CHOICE { good [0] IMPLICIT NULL, revoked [1] IMPLICIT RevokedInfo, unknown [2] IMPLICIT NULL }
        var tag = response.PeekTag();
        OcspCertificateStatus status;
        DateTimeOffset? revocationTime = null;
        if (tag.HasSameClassAndValue(new Asn1Tag(TagClass.ContextSpecific, 0)))
        {
            response.ReadNull(new Asn1Tag(TagClass.ContextSpecific, 0));
            status = OcspCertificateStatus.Good;
        }
        else if (tag.HasSameClassAndValue(new Asn1Tag(TagClass.ContextSpecific, 1)))
        {
            // RevokedInfo ::= SEQUENCE { revocationTime GeneralizedTime, revocationReason [0] EXPLICIT CRLReason OPTIONAL }
            revocationTime = response.ReadSequence(new Asn1Tag(TagClass.ContextSpecific, 1)).ReadGeneralizedTime();
            status = OcspCertificateStatus.Revoked;
        }
        else
        {
            response.ReadNull(new Asn1Tag(TagClass.ContextSpecific, 2));
            status = OcspCertificateStatus.Unknown;
        }

        var thisUpdate = response.ReadGeneralizedTime();
        DateTimeOffset? nextUpdate = null;
        if (response.HasData && response.PeekTag().HasSameClassAndValue(new Asn1Tag(TagClass.ContextSpecific, 0)))
        {
            nextUpdate = response.ReadSequence(new Asn1Tag(TagClass.ContextSpecific, 0)).ReadGeneralizedTime();
        }

        // singleExtensions [1] EXPLICIT Extensions OPTIONAL
        DateTimeOffset? archiveCutoff = null;
        if (response.HasData && !ReadExtensions(response, out archiveCutoff))
        {
            hasUnknownExtension = true;
        }

        return new OcspSingleResponseData(algorithm, nameHash, keyHash, serialNumber, status, revocationTime, thisUpdate, nextUpdate, archiveCutoff, hasUnknownExtension);
    }

    /// <summary>Reads <c>[1] EXPLICIT Extensions</c>; <see langword="false"/> when the data is something else, or has a critical extension that is not known.</summary>
    private static bool ReadExtensions(AsnReader reader, out DateTimeOffset? archiveCutoff)
    {
        archiveCutoff = null;
        if (!reader.PeekTag().HasSameClassAndValue(ExtensionsTag))
            return false;

        DateTimeOffset? cutoff = null;
        var result = RevocationReader.ReadExtensions(reader.ReadSequence(ExtensionsTag), (id, value) =>
        {
            if (id == ArchiveCutoffOid)
            {
                cutoff = value.ReadGeneralizedTime();
            }

            return id is NonceOid or CrlReferencesOid or ArchiveCutoffOid or ExtendedRevokeOid;
        });
        archiveCutoff = cutoff;
        return result;
    }
}
