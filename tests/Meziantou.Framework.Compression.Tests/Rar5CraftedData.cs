using System.Numerics;

namespace Meziantou.Framework.Compression.Tests;

/// <summary>Writes the compressed data of a RAR5 file (the symbols are chosen by the caller: there is no match finder).</summary>
internal sealed class Rar5CraftedData
{
    private const int MaxBlockBits = 8 * 64 * 1024;

    private readonly RarFlatCode _precode = new(20);
    private readonly RarFlatCode _main = new(306);
    private readonly RarFlatCode _distance;
    private readonly RarFlatCode _lowDistance = new(16);
    private readonly RarFlatCode _repeat = new(44);
    private readonly List<byte> _output = [];
    private RarBitWriter _block = new();
    private bool _hasTables;
    private bool _blockHasTables;

    public Rar5CraftedData(bool extendedDistances = false)
    {
        _distance = new RarFlatCode(extendedDistances ? 80 : 64);
    }

    public void Literal(byte value) => WriteMain(value);

    public void Literals(ReadOnlySpan<byte> values)
    {
        foreach (var value in values)
        {
            WriteMain(value);
        }
    }

    public void Match(long distance, int length)
    {
        length -= 2 + (distance > 0x100 ? 1 : 0) + (distance > 0x2000 ? 1 : 0) + (distance > 0x40000 ? 1 : 0);
        var (lengthSlot, lengthBits, lengthExtra) = GetLengthSlot(length);
        WriteMain(262 + lengthSlot);
        _block.Write(lengthExtra, lengthBits);

        var value = (ulong)distance - 1;
        if (value < 4)
        {
            _distance.Write(_block, (int)value);
            return;
        }

        var bitCount = BitOperations.Log2(value) - 1;
        _distance.Write(_block, ((bitCount + 1) * 2) + (int)((value >> bitCount) & 1));
        var extra = value & ((1UL << bitCount) - 1);
        if (bitCount >= 4)
        {
            _block.Write(extra >> 4, bitCount - 4);
            _lowDistance.Write(_block, (int)(extra & 15));
        }
        else
        {
            _block.Write(extra, bitCount);
        }
    }

    /// <summary>Repeats the last match.</summary>
    public void RepeatMatch() => WriteMain(257);

    /// <summary>A match with one of the 4 last distances.</summary>
    public void RepeatDistance(int index, int length)
    {
        WriteMain(258 + index);
        var (slot, bits, extra) = GetLengthSlot(length - 2);
        _repeat.Write(_block, slot);
        _block.Write(extra, bits);
    }

    /// <summary>A filter of the block of <paramref name="length"/> bytes that starts <paramref name="start"/> bytes after the current position.</summary>
    /// <param name="start">The start of the block.</param>
    /// <param name="length">The length of the block.</param>
    /// <param name="type">0 for DELTA, 1 for E8, 2 for E8E9, 3 for ARM.</param>
    /// <param name="channels">The number of channels of DELTA.</param>
    public void Filter(uint start, uint length, int type, int channels = 1)
    {
        WriteMain(256);
        WriteFilterData(start);
        WriteFilterData(length);
        _block.Write((uint)type, 3);
        if (type is 0)
        {
            _block.Write((uint)channels - 1, 5);
        }

        void WriteFilterData(uint value)
        {
            var byteCount = value is 0 ? 1 : (BitOperations.Log2(value) / 8) + 1;
            _block.Write((uint)byteCount - 1, 2);
            for (var i = 0; i < byteCount; i++)
            {
                _block.Write((byte)(value >> (i * 8)), 8);
            }
        }
    }

    /// <summary>Ends the current block. The next one keeps the tables, unless <paramref name="newTables"/> is set.</summary>
    public void EndBlock(bool last = false, bool newTables = false)
    {
        if (_block.BitCount is 0)
        {
            // A block is not empty
            _hasTables = false;
        }

        EnsureTables();
        var bitCount = _block.BitCount;
        var content = _block.ToArray();
        var tables = _blockHasTables;
        var flags = (byte)(((bitCount - 1) & 7) | (2 << 3) | (last ? 0x40u : 0) | (tables ? 0x80u : 0));
        var size = content.Length;
        _output.AddRange([flags, (byte)(0x5A ^ flags ^ size ^ (size >> 8) ^ (size >> 16)), (byte)size, (byte)(size >> 8), (byte)(size >> 16)]);
        _output.AddRange(content);
        _block = new RarBitWriter();
        _blockHasTables = false;
        if (newTables)
        {
            _hasTables = false;
        }
    }

    public byte[] ToArray()
    {
        EndBlock(last: true);
        return _output.ToArray();
    }

    private void EnsureTables()
    {
        if (_hasTables)
            return;

        _hasTables = true;
        _blockHasTables = true;
        foreach (var length in _precode.Lengths)
        {
            _block.Write(length, 4);
        }

        foreach (var code in (RarFlatCode[])[_main, _distance, _lowDistance, _repeat])
        {
            foreach (var length in code.Lengths)
            {
                _precode.Write(_block, length);
            }
        }
    }

    private void WriteMain(int symbol)
    {
        if (_block.BitCount > MaxBlockBits)
        {
            EndBlock();
        }

        EnsureTables();
        _main.Write(_block, symbol);
    }

    private static (int Slot, int BitCount, uint Extra) GetLengthSlot(int value)
    {
        if (value < 8)
            return (value, 0, 0);

        var bitCount = BitOperations.Log2((uint)value) - 2;
        return (((bitCount + 1) * 4) + ((value >> bitCount) & 3), bitCount, (uint)value & ((1u << bitCount) - 1));
    }
}
