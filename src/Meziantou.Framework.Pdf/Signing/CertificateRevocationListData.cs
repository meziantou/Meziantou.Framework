using System.Formats.Asn1;

namespace Meziantou.Framework.Pdf.Signing;

/// <summary>
/// A certificate revocation list (RFC 5280, 5.1), as read from a document: the issuer, the times, the revoked
/// certificates, and what its signature covers.
/// </summary>
internal sealed class CertificateRevocationListData
{
    private CertificateRevocationListData()
    {
    }

    public byte[] Issuer { get; private set; } = [];

    public DateTimeOffset ThisUpdate { get; private set; }

    public DateTimeOffset? NextUpdate { get; private set; }

    public List<(byte[] SerialNumber, DateTimeOffset RevocationDate)> RevokedCertificates { get; } = [];

    public ReadOnlyMemory<byte> SignedData { get; private set; }

    public string SignatureAlgorithm { get; private set; } = "";

    public ReadOnlyMemory<byte>? SignatureParameters { get; private set; }

    public byte[] Signature { get; private set; } = [];

    /// <summary>Reads a revocation list; <see langword="null"/> when the data is not one.</summary>
    public static CertificateRevocationListData? TryRead(ReadOnlyMemory<byte> data)
    {
        try
        {
            // CertificateList ::= SEQUENCE { tbsCertList, signatureAlgorithm, signatureValue BIT STRING }
            var outer = new AsnReader(data, AsnEncodingRules.DER);
            var list = outer.ReadSequence();
            var result = new CertificateRevocationListData { SignedData = list.PeekEncodedValue() };
            var tbs = list.ReadSequence();
            (result.SignatureAlgorithm, result.SignatureParameters) = RevocationReader.ReadAlgorithm(list);
            result.Signature = RevocationReader.ReadSignature(list);
            list.ThrowIfNotEmpty();

            // TBSCertList: version is optional, then signature, issuer, thisUpdate, nextUpdate, revokedCertificates, crlExtensions [0]
            if (tbs.PeekTag().HasSameClassAndValue(Asn1Tag.Integer))
            {
                tbs.ReadInteger();
            }

            tbs.ReadSequence();
            result.Issuer = tbs.ReadEncodedValue().ToArray();
            result.ThisUpdate = RevocationReader.ReadTime(tbs);
            if (tbs.HasData && (tbs.PeekTag().HasSameClassAndValue(new Asn1Tag(UniversalTagNumber.UtcTime)) || tbs.PeekTag().HasSameClassAndValue(new Asn1Tag(UniversalTagNumber.GeneralizedTime))))
            {
                result.NextUpdate = RevocationReader.ReadTime(tbs);
            }

            if (tbs.HasData && tbs.PeekTag().HasSameClassAndValue(Asn1Tag.Sequence))
            {
                var revoked = tbs.ReadSequence();
                while (revoked.HasData)
                {
                    var entry = revoked.ReadSequence();
                    var serialNumber = entry.ReadIntegerBytes().ToArray();
                    result.RevokedCertificates.Add((serialNumber, RevocationReader.ReadTime(entry)));
                }
            }

            return result;
        }
        catch (AsnContentException)
        {
            return null;
        }
    }
}
