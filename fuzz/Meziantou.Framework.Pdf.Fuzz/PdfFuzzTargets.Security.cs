using System.Globalization;
using System.Security.Cryptography;
using System.Security.Cryptography.Pkcs;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using Meziantou.Framework.Fuzzing;
using Meziantou.Framework.Pdf.Security;

namespace Meziantou.Framework.Pdf.Fuzz;

public static partial class PdfFuzzTargets
{
    // AES-128, AES-256, triple DES, DES and RC2
    private static readonly string[] SeedAlgorithms = ["2.16.840.1.101.3.4.1.2", "2.16.840.1.101.3.4.1.42", "1.2.840.113549.3.7", "1.3.14.3.2.7", "1.2.840.113549.3.2"];

    private static readonly Lazy<X509Certificate2> RecipientCertificate = new(CreateRecipientCertificate);

    private static byte[] AesFuzzKey => [.. Enumerable.Range(1, 16).Select(value => (byte)value)];

    /// <summary>
    /// The first byte selects the algorithm that encrypts the seed of a document for a certificate, the second one the length of
    /// the seed, and the rest is another key, of any length. The document opens with the key the seed was encrypted with
    /// (an empty rest), or by chance, and only throws <see cref="PdfException"/> with another key.
    /// </summary>
    [FuzzTarget("pdf-certificate-key", MaxLength = 256)]
    [FuzzSeedSource(nameof(GetCertificateKeySeeds))]
    internal static void CertificateKey(byte algorithm, byte seedLength, ReadOnlySpan<byte> key)
    {
        var certificate = RecipientCertificate.Value;
        var envelope = new EnvelopedCms(new ContentInfo(new byte[seedLength]), new AlgorithmIdentifier(new Oid(FuzzReader.Pick(SeedAlgorithms, algorithm))));
        envelope.Encrypt(new CmsRecipient(certificate));
        var content = envelope.Encode();
        var hasOtherKey = !key.IsEmpty;
        if (hasOtherKey)
        {
            // The first byte is not used, so that the key can be empty. PKCS #1 v1.5 adds at least 11 bytes
            using var publicKey = certificate.GetRSAPublicKey()!;
            var maxLength = (publicKey.KeySize / 8) - 11;
            key = key[1..];
            envelope.Decode(content);
            publicKey.Encrypt(key.Length > maxLength ? key[..maxLength] : key, RSAEncryptionPadding.Pkcs1).CopyTo(content, content.AsSpan().IndexOf(envelope.RecipientInfos[0].EncryptedKey));
        }

        var file = new StringBuilder("%PDF-1.7\n1 0 obj\n<< /Type /Catalog /Pages 2 0 R >>\nendobj\n2 0 obj\n<< /Type /Pages /Kids [] /Count 0 >>\nendobj\n");
        file.Append("trailer\n<< /Size 3 /Root 1 0 R /Encrypt << /Filter /Adobe.PubSec /SubFilter /adbe.pkcs7.s4 /V 2 /R 3 /Length 128 /Recipients [<");
        file.Append(CultureInfo.InvariantCulture, $"{Convert.ToHexString(content)}>] >> >>\n%%EOF");
        try
        {
            var document = PdfDocument.Open(Encoding.ASCII.GetBytes(file.ToString()), new PdfReadOptions { Certificate = certificate });
            FuzzAssert.True(document.IsEncrypted, "The document is not encrypted");
        }
        catch (PdfException ex)
        {
            FuzzAssert.True(hasOtherKey || seedLength < 20 || ex is not PdfPasswordException, $"The document does not open with its certificate: {ex.Message}");
        }
    }

    private static IEnumerable<(string Name, byte[] Data)> GetCertificateKeySeeds()
    {
        for (byte algorithm = 0; algorithm < SeedAlgorithms.Length; algorithm++)
        {
            yield return ($"algorithm-{algorithm}", [algorithm, 24]);
            yield return ($"algorithm-{algorithm}-short-seed", [algorithm, 19]);
            foreach (var length in (int[])[0, 1, 8, 16, 24, 32, 200])
            {
                yield return ($"algorithm-{algorithm}-key-{length}", [algorithm, 24, 0, .. new byte[length]]);
            }
        }
    }

    private static X509Certificate2 CreateRecipientCertificate()
    {
        using var rsa = RSA.Create(2048);
        var request = new CertificateRequest("CN=Recipient", rsa, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        return request.CreateSelfSigned(new DateTimeOffset(2020, 1, 1, 0, 0, 0, TimeSpan.Zero), new DateTimeOffset(2100, 1, 1, 0, 0, 0, TimeSpan.Zero));
    }

    /// <summary>
    /// The input is the data of an encrypted string or stream: the decryption reads the data as the decryption of all its
    /// blocks at once does, without the padding of the last block when it is valid; data encrypted is decrypted back.
    /// </summary>
    [FuzzTarget("pdf-aes-decryption")]
    [FuzzSeedSource(nameof(GetAesDecryptionSeeds))]
    [FuzzDictionary(nameof(GetAesDecryptionTokens))]
    internal static void AesDecryption(ReadOnlySpan<byte> data)
    {
        using var aes = Aes.Create();
        aes.Key = AesFuzzKey;
        var decrypted = SecurityHandler.DecryptAes(aes, data);
        if (data.Length < 32)
        {
            FuzzAssert.True(decrypted.Length == 0, "The data shorter than two blocks is not empty");
        }
        else
        {
            var plain = aes.DecryptCbc(data.Slice(16, (data.Length - 16) / 16 * 16), data[..16], PaddingMode.None);
            var padding = plain[^1];
            var expected = padding is >= 1 and <= 16 && plain.AsSpan(plain.Length - padding).IndexOfAnyExcept(padding) < 0 ? plain[..^padding] : plain;
            FuzzAssert.True(decrypted.AsSpan().SequenceEqual(expected), "The data is not decrypted as all its blocks at once");
        }

        var encrypted = SecurityHandler.EncryptAes(aes, data);
        FuzzAssert.True(encrypted.Length == 16 + ((data.Length / 16) + 1) * 16, "The encrypted data does not have the length of the padded data and the initialization vector");
        FuzzAssert.True(SecurityHandler.DecryptAes(aes, encrypted).AsSpan().SequenceEqual(data), "The data encrypted is not decrypted back");
    }

    private static IEnumerable<(string Name, byte[] Data)> GetAesDecryptionSeeds()
    {
        using var aes = Aes.Create();
        aes.Key = AesFuzzKey;
        var iv = new byte[16];
        yield return ("aes-empty", Array.Empty<byte>());
        yield return ("aes-short", new byte[31]);
        yield return ("aes-one-block", [.. iv, .. aes.EncryptCbc("Hello world"u8, iv, PaddingMode.PKCS7)]);
        yield return ("aes-padding-block", [.. iv, .. aes.EncryptCbc("0123456789ABCDEF"u8, iv, PaddingMode.PKCS7)]);
        yield return ("aes-invalid-padding", [.. iv, .. aes.EncryptCbc("0123456789AB\u0004\u0004\u0003\u0004"u8, iv, PaddingMode.None)]);
        yield return ("aes-trailing-bytes", [.. iv, .. aes.EncryptCbc("A longer text of several blocks"u8, iv, PaddingMode.PKCS7), 1, 2, 3]);
    }

    /// <summary>The blocks that decrypt to each valid padding after a zero initialization vector or block.</summary>
    private static List<byte[]> GetAesDecryptionTokens()
    {
        using var aes = Aes.Create();
        aes.Key = AesFuzzKey;
        var tokens = new List<byte[]> { new byte[16] };
        for (var padding = 1; padding <= 16; padding++)
        {
            var block = new byte[16];
            block.AsSpan().Fill((byte)padding);
            tokens.Add(aes.EncryptCbc(block, new byte[16], PaddingMode.None));
        }

        return tokens;
    }
}
