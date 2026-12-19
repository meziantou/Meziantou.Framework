using System.Buffers.Binary;
using System.Numerics;
using System.Text;
using System.Text.Unicode;

namespace Meziantou.Framework.WebPlatform.Encodings;

/// <summary>
/// The strings of the large UTF-8 inputs decoded recently (e.g. a script that every page of a site includes): decoding the
/// same input again returns the same string instead of a new one. A string of 85 KB or more is allocated in the large
/// object heap, which only a full garbage collection frees: a process that loads many pages decoded the same scripts again
/// and again, and these strings triggered most of its full collections.
/// </summary>
/// <remarks>
/// An input is looked up by its length and a hash of some of its bytes, then the cached string is compared with the
/// decoding of the input, without allocating: a string is returned only when it is the decoding of the input. The strings
/// are weakly referenced: the cache does not keep them alive.
/// </remarks>
internal static class DecodedTextCache
{
    /// <summary>The smallest input that is cached: its string is in the large object heap.</summary>
    public const int MinimumLength = 42 * 1024;

    private const int Capacity = 16;
    private const int SampleCount = 64;

    private static readonly Lock Lock = new();
    private static readonly Entry?[] Entries = new Entry?[Capacity];
    private static int s_next;

    /// <summary>Returns <c>Encoding.UTF8.GetString(input)</c>, the string of a previous call when it is the same.</summary>
    public static string GetUtf8String(ReadOnlySpan<byte> input)
    {
        if (input.Length < MinimumLength)
            return Encoding.UTF8.GetString(input);

        var hash = ComputeHash(input);
        string? candidate = null;
        lock (Lock)
        {
            foreach (var entry in Entries)
            {
                if (entry is not null && entry.Length == input.Length && entry.Hash == hash && entry.Text.TryGetTarget(out var text))
                {
                    candidate = text;
                    break;
                }
            }
        }

        if (candidate is not null && IsUtf8Decoding(input, candidate))
            return candidate;

        var result = Encoding.UTF8.GetString(input);
        lock (Lock)
        {
            Entries[s_next] = new Entry(input.Length, hash, new WeakReference<string>(result));
            s_next = (s_next + 1) % Capacity;
        }

        return result;
    }

    /// <summary>A hash of the length and of evenly spaced blocks of 8 bytes, the last block included.</summary>
    private static ulong ComputeHash(ReadOnlySpan<byte> input)
    {
        var hash = (ulong)input.Length;
        var step = (input.Length - 8) / (SampleCount - 1);
        for (var i = 0; i < SampleCount; i++)
        {
            var offset = i == SampleCount - 1 ? input.Length - 8 : i * step;
            hash = (BitOperations.RotateLeft(hash, 5) ^ BinaryPrimitives.ReadUInt64LittleEndian(input[offset..])) * 0x9E3779B97F4A7C15;
        }

        return hash;
    }

    /// <summary>Gets whether a string is the decoding of an input (<c>Encoding.UTF8.GetString</c>), decoded in parts on the stack.</summary>
    private static bool IsUtf8Decoding(ReadOnlySpan<byte> input, string text)
    {
        Span<char> buffer = stackalloc char[1024];
        var remaining = text.AsSpan();
        while (true)
        {
            // The invalid sequences are replaced as Encoding.UTF8 replaces them (the input is complete: a part ends after a
            // complete sequence)
            var status = Utf8.ToUtf16(input, buffer, out var read, out var written, replaceInvalidSequences: true, isFinalBlock: true);
            if (written > remaining.Length || !buffer[..written].SequenceEqual(remaining[..written]))
                return false;

            remaining = remaining[written..];
            input = input[read..];
            if (status != System.Buffers.OperationStatus.DestinationTooSmall)
                return status == System.Buffers.OperationStatus.Done && remaining.IsEmpty;
        }
    }

    private sealed record Entry(int Length, ulong Hash, WeakReference<string> Text);
}
