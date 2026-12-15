using System.Security.Cryptography;
using Meziantou.Framework.Fuzzing;
using Meziantou.Framework.Pdf.Security;

namespace Meziantou.Framework.Pdf.Fuzz;

public static partial class PdfFuzzTargets
{
    private static byte[] AesFuzzKey => [.. Enumerable.Range(1, 16).Select(value => (byte)value)];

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
