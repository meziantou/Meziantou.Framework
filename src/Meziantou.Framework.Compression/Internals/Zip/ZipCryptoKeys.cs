using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text;

namespace Meziantou.Framework.Compression.Internals.Zip;

/// <summary>
/// The 3 keys of the traditional PKWARE encryption (ZipCrypto, APPNOTE 6.1), initialized from the bytes of the password, which
/// both directions update with the plain bytes.
/// </summary>
[StructLayout(LayoutKind.Auto)]
internal struct ZipCryptoKeys
{
    /// <summary>The length of the encryption header that precedes the content.</summary>
    public const int HeaderLength = 12;

    private uint _key0;
    private uint _key1;
    private uint _key2;

    public static ZipCryptoKeys Create(string password, Encoding encoding)
    {
        var keys = new ZipCryptoKeys
        {
            _key0 = 0x12345678,
            _key1 = 0x23456789,
            _key2 = 0x34567890,
        };

        var bytes = encoding.GetBytes(password);
        keys.Encrypt(bytes, bytes);
        return keys;
    }

    public void Decrypt(Span<byte> data)
    {
        // The keys are kept in local variables, which stay in registers during the loop
        var (key0, key1, key2) = (_key0, _key1, _key2);
        for (var i = 0; i < data.Length; i++)
        {
            var value = (byte)(data[i] ^ KeyStreamByte(key2));
            data[i] = value;
            UpdateKeys(ref key0, ref key1, ref key2, value);
        }

        (_key0, _key1, _key2) = (key0, key1, key2);
    }

    public void Encrypt(ReadOnlySpan<byte> source, Span<byte> destination)
    {
        var (key0, key1, key2) = (_key0, _key1, _key2);
        for (var i = 0; i < source.Length; i++)
        {
            var value = source[i];
            destination[i] = (byte)(value ^ KeyStreamByte(key2));
            UpdateKeys(ref key0, ref key1, ref key2, value);
        }

        (_key0, _key1, _key2) = (key0, key1, key2);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static byte KeyStreamByte(uint key2)
    {
        var temp = (key2 | 2) & 0xFFFF;
        return (byte)(unchecked(temp * (temp ^ 1)) >> 8);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void UpdateKeys(ref uint key0, ref uint key1, ref uint key2, byte value)
    {
        key0 = ZipCrc32.Update(key0, value);
        key1 = unchecked(((key1 + (key0 & 0xFF)) * 134775813) + 1);
        key2 = ZipCrc32.Update(key2, (byte)(key1 >> 24));
    }
}
