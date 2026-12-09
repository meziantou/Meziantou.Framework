using System.Security.Cryptography;
using Meziantou.Framework.Fuzzing;
using Meziantou.Framework.Pdf.Security;

namespace Meziantou.Framework.Pdf.Fuzz;

public static partial class PdfFuzzTargets
{
    // A property: the targets of the partial files are created in the static initializer, in any order
    private static byte[] AesFuzzKey => [.. Enumerable.Range(1, 16).Select(value => (byte)value)];

    private static FuzzTarget[] SecurityTargets =>
    [
        new("pdf-aes-decryption", AesDecryption) { Seeds = GetAesDecryptionSeeds, Dictionary = GetAesDecryptionTokens(), DictionaryEncoding = FuzzDictionaryEncoding.Binary },
    ];

    /// <summary>
    /// The input is the data of an encrypted string or stream: the decryption reads the data as the decryption of all its
    /// blocks at once does, without the padding of the last block when it is valid; data encrypted is decrypted back.
    /// </summary>
    private static void AesDecryption(ReadOnlySpan<byte> data)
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

    private static IEnumerable<FuzzSeed> GetAesDecryptionSeeds()
    {
        using var aes = Aes.Create();
        aes.Key = AesFuzzKey;
        var iv = new byte[16];
        yield return new FuzzSeed("aes-empty", Array.Empty<byte>());
        yield return new FuzzSeed("aes-short", new byte[31]);
        yield return new FuzzSeed("aes-one-block", (byte[])[.. iv, .. aes.EncryptCbc("Hello world"u8, iv, PaddingMode.PKCS7)]);
        yield return new FuzzSeed("aes-padding-block", (byte[])[.. iv, .. aes.EncryptCbc("0123456789ABCDEF"u8, iv, PaddingMode.PKCS7)]);
        yield return new FuzzSeed("aes-invalid-padding", (byte[])[.. iv, .. aes.EncryptCbc("0123456789AB\u0004\u0004\u0003\u0004"u8, iv, PaddingMode.None)]);
        yield return new FuzzSeed("aes-trailing-bytes", (byte[])[.. iv, .. aes.EncryptCbc("A longer text of several blocks"u8, iv, PaddingMode.PKCS7), 1, 2, 3]);
    }

    /// <summary>The blocks that decrypt to each valid padding after a zero initialization vector or block.</summary>
    private static string[] GetAesDecryptionTokens()
    {
        using var aes = Aes.Create();
        aes.Key = AesFuzzKey;
        var tokens = new List<string> { FuzzTarget.BinaryToken(new byte[16]) };
        for (var padding = 1; padding <= 16; padding++)
        {
            var block = new byte[16];
            block.AsSpan().Fill((byte)padding);
            tokens.Add(FuzzTarget.BinaryToken(aes.EncryptCbc(block, new byte[16], PaddingMode.None)));
        }

        return [.. tokens];
    }
}
