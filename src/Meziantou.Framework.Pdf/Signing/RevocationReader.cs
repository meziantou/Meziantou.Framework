using System.Diagnostics.CodeAnalysis;
using System.Formats.Asn1;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;

namespace Meziantou.Framework.Pdf.Signing;

/// <summary>The parts the revocation lists and the OCSP responses share.</summary>
internal static class RevocationReader
{
    private const string Sha1Oid = "1.3.14.3.2.26";

    private static readonly TimeSpan ClockSkew = TimeSpan.FromMinutes(10);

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

    /// <summary>
    /// Whether evidence is from the future, more than what a clock can be late by: it cannot say that a certificate is good.
    /// </summary>
    public static bool IsInFuture(DateTimeOffset thisUpdate, DateTimeOffset now) => thisUpdate > now + ClockSkew;

    /// <summary>
    /// Extensions ::= SEQUENCE OF SEQUENCE { extnID OBJECT IDENTIFIER, critical BOOLEAN DEFAULT FALSE, extnValue OCTET STRING }
    /// </summary>
    /// <returns><see langword="false"/> when the extensions cannot be read, or when a critical one is not known: the data must not say that a certificate is good (RFC 5280, 5.2; RFC 6960, 4.4).</returns>
    /// <param name="reader">The reader, at the extensions.</param>
    /// <param name="read">Reads the value of an extension; it returns <see langword="false"/> when it does not know the extension.</param>
    public static bool ReadExtensions(AsnReader reader, Func<string, AsnReader, bool> read)
    {
        // The rest of the data is used when the extensions are malformed: a certificate it revokes stays revoked
        try
        {
            var result = true;
            var extensions = reader.ReadSequence();
            while (extensions.HasData)
            {
                var extension = extensions.ReadSequence();
                var id = extension.ReadObjectIdentifier();
                var isCritical = extension.HasData && extension.PeekTag().HasSameClassAndValue(Asn1Tag.Boolean) && extension.ReadBoolean();
                var isKnown = read(id, new AsnReader(extension.ReadOctetString(), AsnEncodingRules.DER));
                extension.ThrowIfNotEmpty();
                result &= isKnown || !isCritical;
            }

            return result;
        }
        catch (AsnContentException)
        {
            return false;
        }
    }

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
