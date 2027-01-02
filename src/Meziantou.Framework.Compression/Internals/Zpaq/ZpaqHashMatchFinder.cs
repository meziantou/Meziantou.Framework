using System.Buffers.Binary;

namespace Meziantou.Framework.Compression.Internals.Zpaq;

/// <summary>Finds the matches with a hash table, where each row has the positions of a few previous occurrences.</summary>
internal sealed class ZpaqHashMatchFinder : ZpaqLz77MatchFinder
{
    // A longer match is not searched
    private const int GoodLength = 128;

    private readonly byte[] _data;
    private readonly int _length;
    private readonly int _minLength;
    private readonly int _rowMask;
    private readonly int _hashShift;

    // The positions, plus 1
    private readonly int[] _table;

    /// <param name="data">The data.</param>
    /// <param name="length">The length of the data.</param>
    /// <param name="minLength">The minimum length of a match, from 4 to 8.</param>
    /// <param name="rowBits">The base-2 logarithm of the number of items of a row.</param>
    /// <param name="tableBits">The base-2 logarithm of the number of items of the table.</param>
    public ZpaqHashMatchFinder(byte[] data, int length, int minLength, int rowBits, int tableBits)
    {
        _data = data;
        _length = length;
        _minLength = minLength;
        _rowMask = (1 << rowBits) - 1;
        _hashShift = 64 - tableBits;
        _table = new int[1 << tableBits];
    }

    public override ZpaqLz77Match Find(int position, bool hasLiterals)
    {
        if (_length - position < sizeof(ulong))
            return default;

        var data = _data.AsSpan(0, _length);
        var row = GetHash(position);
        var best = default(ZpaqLz77Match);
        var bestLength = _minLength - 1;
        var bestScore = 0;
        for (var i = 0; i <= _rowMask; i++)
        {
            var candidate = _table[row ^ i] - 1;
            if (candidate < 0 || position + bestLength >= data.Length || data[candidate + bestLength] != data[position + bestLength])
                continue;

            var length = GetMatchLength(data, position, candidate);
            var score = (length * 8) - GetBitLength(position - candidate) - (hasLiterals ? 2 : 0) - 11;
            if (length > bestLength && score > bestScore)
            {
                best = new(length, position - candidate, 0);
                bestLength = length;
                bestScore = score;
                if (length >= GoodLength)
                    break;
            }
        }

        return best;
    }

    public override void Advance(int position, int length)
    {
        var end = Math.Min(position + length, _length - sizeof(ulong) + 1);
        for (; position < end; position++)
        {
            // An item of the row is replaced at random
            _table[GetHash(position) ^ ((int)(((uint)position * 1234547) >> 19) & _rowMask)] = position + 1;
        }
    }

    private int GetHash(int position)
    {
        var value = BinaryPrimitives.ReadUInt64LittleEndian(_data.AsSpan(position)) << (64 - (_minLength * 8));
        return (int)((value * 0x9E3779B97F4A7C15) >> _hashShift);
    }
}
