using System.Diagnostics.CodeAnalysis;
using System.Formats.Asn1;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;

namespace Meziantou.Framework.Pdf.Signing;

/// <summary>The parts the revocation lists and the OCSP responses share.</summary>
internal static class RevocationReader
{
    private const string Sha1Oid = "1.3.14.3.2.26";

    /// <summary>AlgorithmIdentifier ::= SEQUENCE { algorithm OBJECT IDENTIFIER, parameters ANY OPTIONAL }</summary>
    public static (string Algorithm, ReadOnlyMemory<byte>? Parameters) ReadAlgorithm(AsnReader reader)
    {
        var algorithm = reader.ReadSequence();
        var oid = algorithm.ReadObjectIdentifier();
        ReadOnlyMemory<byte>? parameters = algorithm.HasData ? algorithm.ReadEncodedValue() : null;
        algorithm.ThrowIfNotEmpty();
        return (oid, parameters);
    }

    /// <summary>A signature value: a BIT STRING without unused bits.</summary>
    public static byte[] ReadSignature(AsnReader reader)
    {
        var signature = reader.ReadBitString(out var unusedBits);
        if (unusedBits != 0)
            throw new AsnContentException("The signature has unused bits");

        return signature;
    }

    /// <summary>Time ::= CHOICE { utcTime UTCTime, generalTime GeneralizedTime } (RFC 5280, 4.1.2.5)</summary>
    public static DateTimeOffset ReadTime(AsnReader reader) => reader.PeekTag().HasSameClassAndValue(new Asn1Tag(UniversalTagNumber.UtcTime)) ? reader.ReadUtcTime() : reader.ReadGeneralizedTime();

    [SuppressMessage("Security", "CA5350:Do Not Use Weak Cryptographic Algorithms", Justification = "SHA-1 identifies certificates in OCSP (RFC 6960, 4.1.1), it is not used for security")]
    public static byte[]? Hash(string algorithm, ReadOnlySpan<byte> data) => algorithm switch
    {
        Sha1Oid => SHA1.HashData(data),
        "2.16.840.1.101.3.4.2.1" => SHA256.HashData(data),
        "2.16.840.1.101.3.4.2.2" => SHA384.HashData(data),
        "2.16.840.1.101.3.4.2.3" => SHA512.HashData(data),
        _ => null,
    };

    /// <summary>The SHA-1 digest of the public key of a certificate, without the tag, the length and the unused bits of its BIT STRING (RFC 6960, 4.1.1).</summary>
    public static byte[] GetKeyHash(X509Certificate2 certificate) => Hash(Sha1Oid, certificate.PublicKey.EncodedKeyValue.RawData)!;
}
