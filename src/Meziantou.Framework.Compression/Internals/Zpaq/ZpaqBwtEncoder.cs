using System.Buffers.Binary;

namespace Meziantou.Framework.Compression.Internals.Zpaq;

/// <summary>Encodes data for <see cref="ZpaqBwtTransform"/>.</summary>
internal static class ZpaqBwtEncoder
{
    private const byte EndOfData = 255;

    public static byte[] Encode(ReadOnlySpan<byte> data)
    {
        // The byte before each suffix, the end of the data being before the first one
        var suffixes = ZpaqSuffixArray.Create(data);
        var result = new byte[suffixes.Length + sizeof(uint)];
        var index = 0;
        for (var i = 0; i < suffixes.Length; i++)
        {
            var suffix = suffixes[i];
            if (suffix is 0)
            {
                index = i;
                result[i] = EndOfData;
            }
            else
            {
                result[i] = data[suffix - 1];
            }
        }

        BinaryPrimitives.WriteInt32LittleEndian(result.AsSpan(suffixes.Length), index);
        return result;
    }
}
