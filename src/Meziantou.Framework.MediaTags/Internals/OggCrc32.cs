using System.Buffers.Binary;

namespace Meziantou.Framework.MediaTags.Internals;

/// <summary>
/// CRC-32 implementation for OGG page checksums.
/// Uses the polynomial 0x04C11DB7 with direct (non-reflected) calculation.
/// </summary>
/// <remarks>
/// The bytes are processed 8 at a time with the slicing-by-8 method: table <c>k</c> holds the contribution of
/// a byte followed by <c>k</c> zero bytes, so the 8 lookups of a block are independent of each other.
/// </remarks>
internal static class OggCrc32
{
    private const int TableCount = 8;

    // The 8 tables are stored one after the other: table k starts at index k * 256.
    private static readonly uint[] Table = GenerateTable();

    private static uint[] GenerateTable()
    {
        var table = new uint[TableCount * 256];
        for (uint i = 0; i < 256; i++)
        {
            var crc = i << 24;
            for (var j = 0; j < 8; j++)
            {
                crc = (crc & 0x80000000) != 0
                    ? (crc << 1) ^ 0x04C11DB7
                    : crc << 1;
            }

            table[i] = crc;
        }

        for (var k = 1; k < TableCount; k++)
        {
            for (var i = 0; i < 256; i++)
            {
                var previous = table[((k - 1) * 256) + i];
                table[(k * 256) + i] = (previous << 8) ^ table[previous >> 24];
            }
        }

        return table;
    }

    public static uint Compute(ReadOnlySpan<byte> data) => Update(0, data);

    public static uint Update(uint crc, ReadOnlySpan<byte> data)
    {
        ReadOnlySpan<uint> table = Table;

        while (data.Length >= 8)
        {
            var high = crc ^ BinaryPrimitives.ReadUInt32BigEndian(data);
            var low = BinaryPrimitives.ReadUInt32BigEndian(data[4..]);
            crc = table[(7 * 256) + (int)(high >> 24)] ^
                  table[(6 * 256) + (int)((high >> 16) & 0xFF)] ^
                  table[(5 * 256) + (int)((high >> 8) & 0xFF)] ^
                  table[(4 * 256) + (int)(high & 0xFF)] ^
                  table[(3 * 256) + (int)(low >> 24)] ^
                  table[(2 * 256) + (int)((low >> 16) & 0xFF)] ^
                  table[(1 * 256) + (int)((low >> 8) & 0xFF)] ^
                  table[(int)(low & 0xFF)];
            data = data[8..];
        }

        foreach (var b in data)
        {
            crc = (crc << 8) ^ table[(int)((crc >> 24) ^ b)];
        }

        return crc;
    }
}
