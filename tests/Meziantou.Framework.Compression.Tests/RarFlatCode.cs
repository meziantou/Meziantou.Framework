using System.Numerics;

namespace Meziantou.Framework.Compression.Tests;

/// <summary>A complete canonical Huffman code whose symbols have nearly all the same length.</summary>
internal sealed class RarFlatCode
{
    private readonly uint[] _codes;

    public RarFlatCode(int symbolCount)
    {
        var longLength = BitOperations.Log2((uint)symbolCount - 1) + 1;
        var shortCount = (1 << longLength) - symbolCount;
        Lengths = new byte[symbolCount];
        _codes = new uint[symbolCount];
        for (var i = 0; i < symbolCount; i++)
        {
            Lengths[i] = (byte)(i < shortCount ? longLength - 1 : longLength);
            _codes[i] = (uint)(i < shortCount ? i : i + shortCount);
        }
    }

    public byte[] Lengths { get; }

    public void Write(RarBitWriter writer, int symbol) => writer.Write(_codes[symbol], Lengths[symbol]);
}
