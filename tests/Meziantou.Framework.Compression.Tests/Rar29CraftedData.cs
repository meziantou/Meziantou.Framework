namespace Meziantou.Framework.Compression.Tests;

/// <summary>Writes the compressed data of a RAR 2.9 file (the symbols are chosen by the caller).</summary>
internal sealed class Rar29CraftedData
{
    // The bytecode of two standard filters of WinRAR
    private static readonly byte[] DeltaProgram = Convert.FromHexString("2F019A4180EC27482F09766DD3EA415B5944E8175CE16C914C4E3F7700");
    private static readonly byte[] E8E9Program = Convert.FromHexString("841B0128111069808000000D13A101C689D280AC9762855CC905C92F8148C8AA981895728881AAC95B0020AB6A03355811A24821B01291F4B8");

    private static readonly int[] LengthBases = [0, 1, 2, 3, 4, 5, 6, 7, 8, 10, 12, 14, 16, 20, 24, 28, 32, 40, 48, 56, 64, 80, 96, 112, 128, 160, 192, 224, 256];
    private static readonly int[] LengthBits = [0, 0, 0, 0, 0, 0, 0, 0, 1, 1, 1, 1, 2, 2, 2, 2, 3, 3, 3, 3, 4, 4, 4, 4, 5, 5, 5, 5];

    private readonly RarFlatCode _precode = new(20);
    private readonly RarFlatCode _main = new(299);
    private readonly RarFlatCode _distance = new(60);
    private readonly RarFlatCode _lowDistance = new(17);
    private readonly RarFlatCode _repeat = new(28);
    private readonly RarBitWriter _writer = new();
    private readonly List<int> _programs = [];

    /// <summary>Starts a LZ block with its tables.</summary>
    public void StartLzBlock()
    {
        _writer.Align();
        _writer.Write(0, 2);
        foreach (var length in _precode.Lengths)
        {
            _writer.Write(length, 4);
        }

        foreach (var code in (RarFlatCode[])[_main, _distance, _lowDistance, _repeat])
        {
            foreach (var length in code.Lengths)
            {
                _precode.Write(_writer, length);
            }
        }
    }

    /// <summary>Ends a LZ block: another block follows.</summary>
    public void EndLzBlock()
    {
        _main.Write(_writer, 256);
        _writer.Write(1, 1);
    }

    /// <summary>Ends the file in a LZ block.</summary>
    public void EndFile()
    {
        _main.Write(_writer, 256);
        _writer.Write(0, 2);
    }

    /// <summary>Appends a PPMd block that starts a model.</summary>
    /// <param name="order">The order of the model, from 2 to 16.</param>
    /// <param name="megabytes">The memory of the model, from 1 to 256.</param>
    /// <param name="data">The data of the range coder.</param>
    public void PpmdBlock(int order, int megabytes, ReadOnlySpan<byte> data)
    {
        _writer.Align();
        _writer.WriteBytes([(byte)(0x80 | 0x20 | (order - 1)), (byte)(megabytes - 1)]);
        _writer.WriteBytes(data);
    }

    public void Literals(ReadOnlySpan<byte> values)
    {
        foreach (var value in values)
        {
            _main.Write(_writer, value);
        }
    }

    public void Match(int distance, int length)
    {
        length -= 3 + (distance >= 0x2000 ? 1 : 0) + (distance >= 0x40000 ? 1 : 0);
        var slot = 0;
        while (LengthBases[slot + 1] <= length)
        {
            slot++;
        }

        _main.Write(_writer, 271 + slot);
        _writer.Write((uint)(length - LengthBases[slot]), LengthBits[slot]);

        // 4 distances without extra bits, 2 slots for each number of bits from 1 to 15, 14 slots of 16 bits, then 12 slots of 18 bits
        var value = distance - 1;
        var distanceSlot = 0;
        var slotBase = 0;
        while (true)
        {
            var bitCount = distanceSlot < 4 ? 0 : distanceSlot < 34 ? (distanceSlot / 2) - 1 : distanceSlot < 48 ? 16 : 18;
            if (value < slotBase + (1 << bitCount))
            {
                _distance.Write(_writer, distanceSlot);
                var extra = value - slotBase;
                if (distanceSlot > 9)
                {
                    _writer.Write((uint)extra >> 4, bitCount - 4);
                    _lowDistance.Write(_writer, extra & 15);
                }
                else
                {
                    _writer.Write((uint)extra, bitCount);
                }

                return;
            }

            slotBase += 1 << bitCount;
            distanceSlot++;
        }
    }

    public void DeltaFilter(uint start, uint length, uint channels) => Filter(DeltaProgram, start, length, channels);

    public void E8E9Filter(uint start, uint length) => Filter(E8E9Program, start, length, register: 0);

    /// <summary>A filter whose code has <paramref name="codeLength"/> bytes: it is padded with zeros.</summary>
    public void DeltaFilterWithPadding(uint start, uint length, uint channels, int codeLength) => Filter(DeltaProgram, start, length, channels, codeLength);

    public byte[] ToArray() => _writer.ToArray();

    private void Filter(byte[] program, uint start, uint length, uint register, int minCodeLength = 0)
    {
        var code = new RarBitWriter();
        var index = _programs.IndexOf(program.Length);
        if (index < 0)
        {
            // The number 0 clears the list of the programs, then adds the first one
            index = _programs.Count;
            _programs.Add(program.Length);
            WriteNumber(index is 0 ? 0 : (uint)index + 1);
            WriteNumber(start);
            WriteNumber(length);
            code.Write(1, 7); // The mask of the registers that follow: the register 0
            WriteNumber(register);
            WriteNumber((uint)program.Length);
            code.WriteBytes(program);
        }
        else
        {
            WriteNumber((uint)index + 1);
            WriteNumber(start);
            WriteNumber(length);
            code.Write(1, 7);
            WriteNumber(register);
        }

        var bytes = code.ToArray();
        if (bytes.Length < minCodeLength)
        {
            Array.Resize(ref bytes, minCodeLength);
        }

        _main.Write(_writer, 257);
        _writer.WriteBytes([0x80 | 0x20 | 0x10 | 7, (byte)(bytes.Length >> 8), (byte)bytes.Length]);
        _writer.WriteBytes(bytes);

        void WriteNumber(uint value)
        {
            var (selector, bitCount) = value switch
            {
                < 0x10 => (0u, 4),
                < 0x100 => (1u, 8),
                < 0x10000 => (2u, 16),
                _ => (3u, 32),
            };
            code.Write(selector, 2);
            code.Write(value, bitCount);
        }
    }
}
