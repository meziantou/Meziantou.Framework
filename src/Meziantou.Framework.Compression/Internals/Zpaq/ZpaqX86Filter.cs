using System.Buffers.Binary;

namespace Meziantou.Framework.Compression.Internals.Zpaq;

/// <summary>
/// The x86 filter (E8E9): the relative addresses of the calls and of the jumps, when their high byte is 0 or 255, are stored as
/// absolute ones, which are repeated more often. Only the 3 low bytes change.
/// </summary>
internal static class ZpaqX86Filter
{
    // The opcode, and the address
    private const int InstructionLength = 5;

    /// <summary>Replaces the absolute addresses with relative ones.</summary>
    public static void Decode(Span<byte> data)
    {
        // An instruction can overlap the address of the previous one: they are restored in order
        var position = 0;
        while (data.Length - position >= InstructionLength)
        {
            var index = data[position..^(InstructionLength - 1)].IndexOfAny((byte)0xE8, (byte)0xE9);
            if (index < 0)
                break;

            position += index;
            AddToAddress(data.Slice(position, InstructionLength), -position);
            position++;
        }
    }

    /// <summary>Replaces the relative addresses with absolute ones.</summary>
    public static void Encode(Span<byte> data)
    {
        // The instructions are changed in the order opposite to the one of Decode
        var end = data.Length - InstructionLength + 1;
        while (end > 0)
        {
            var position = data[..end].LastIndexOfAny((byte)0xE8, (byte)0xE9);
            if (position < 0)
                break;

            AddToAddress(data.Slice(position, InstructionLength), position);
            end = position;
        }
    }

    /// <summary>Adds a value to the 3 low bytes of the address of an instruction, when its high byte is 0 or 255.</summary>
    private static void AddToAddress(Span<byte> instruction, int value)
    {
        if (instruction[4] is not (0 or 255))
            return;

        var address = BinaryPrimitives.ReadUInt32LittleEndian(instruction[1..]);
        BinaryPrimitives.WriteUInt32LittleEndian(instruction[1..], (address & 0xFF000000) | ((address + (uint)value) & 0xFFFFFF));
    }
}
