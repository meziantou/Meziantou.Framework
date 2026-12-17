using System.Diagnostics.CodeAnalysis;

namespace Meziantou.Framework.Imaging.Fuzz;

/// <summary>The byte-level mutations the structure-aware mutators apply inside the parts of a file they locate.</summary>
[SuppressMessage("Security", "CA5394:Do not use insecure randomness", Justification = "The mutations of a fuzzer need no secure randomness.")]
internal static class MutationHelpers
{
    public static readonly uint[] InterestingValues = [0, 1, 2, 3, 4, 7, 8, 15, 16, 17, 31, 32, 63, 64, 65, 127, 128, 255, 256, 1023, 1024, 4095, 4096, 8191, 16384, 32767, 32768, 65535, 65536, 0x7FFFFFFF, 0x80000000, 0xFFFFFFFF];

    /// <summary>Changes one byte or a run of bytes of a range, often near its start when <paramref name="nearStart"/> is set.</summary>
    public static void MutateBytes(Random random, byte[] data, int offset, int length, bool nearStart)
    {
        if (length <= 0)
            return;

        var position = offset + random.Next(nearStart ? Math.Min(length, 24) : length);
        switch (random.Next(6))
        {
            case 0 or 1 or 2:
                data[position] ^= (byte)(1 << random.Next(8));
                break;
            case 3:
                data[position] = (byte)random.Next(256);
                break;
            case 4:
                data[position] = (byte)InterestingValues[random.Next(InterestingValues.Length)];
                break;
            default:
            {
                var run = Math.Min(offset + length - position, 1 + random.Next(8));
                data.AsSpan(position, run).Fill(random.Next(2) == 0 ? (byte)0 : random.Next(2) == 0 ? (byte)0xFF : (byte)random.Next(256));
                break;
            }
        }
    }

    /// <summary>Writes a mutated input into the buffer of the fuzzer, or keeps the input when it is too long.</summary>
    public static int Write(ReadOnlySpan<byte> result, Span<byte> data, int size, int maxSize)
    {
        if (result.Length > maxSize)
            return size;

        result.CopyTo(data);
        return result.Length;
    }
}
