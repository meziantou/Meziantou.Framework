using System.Diagnostics.CodeAnalysis;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace Meziantou.Framework.DnsClient.Protocol;

/// <summary>
/// The last names decoded from a message, by offset. In a compressed message, most owner names are only a pointer to a
/// name that was already decoded: reusing its string avoids allocating it again. An instance is only valid for one message.
/// </summary>
[StructLayout(LayoutKind.Auto)]
internal struct DnsNameCache
{
    private const int Capacity = 8;

    private Entries _entries;
    private int _nextIndex;

    /// <summary>Gets the name at <paramref name="offset"/>, when it is cached and reading it through one more pointer is valid.</summary>
    /// <param name="offset">The offset of the name in the message.</param>
    /// <param name="messageLength">The number of bytes of the message the reader can access.</param>
    /// <param name="maxPointers">The maximum number of compression pointers of a name, including the one to <paramref name="offset"/>.</param>
    /// <param name="value">The name in presentation format.</param>
    public readonly bool TryGetValue(int offset, int messageLength, int maxPointers, [NotNullWhen(true)] out string? value)
    {
        foreach (ref readonly var entry in (ReadOnlySpan<Entry>)_entries)
        {
            if (entry.Offset == offset && entry.Value is not null)
            {
                // Otherwise, the name must be decoded again to report the same error as without the cache
                if (entry.PointerCount < maxPointers && entry.EndOffset <= messageLength)
                {
                    value = entry.Value;
                    return true;
                }

                break;
            }
        }

        value = null;
        return false;
    }

    /// <summary>Adds a name, in place of the oldest one when the cache is full.</summary>
    /// <param name="offset">The offset of the name in the message.</param>
    /// <param name="endOffset">The offset after the last byte read to decode the name, including through the pointers.</param>
    /// <param name="pointerCount">The number of compression pointers followed from <paramref name="offset"/>.</param>
    /// <param name="value">The name in presentation format.</param>
    public void Add(int offset, int endOffset, int pointerCount, string value)
    {
        _entries[_nextIndex] = new Entry(value, offset, endOffset, pointerCount);
        _nextIndex = (_nextIndex + 1) % Capacity;
    }

    [StructLayout(LayoutKind.Auto)]
    private readonly struct Entry(string value, int offset, int endOffset, int pointerCount)
    {
        public readonly string? Value = value;
        public readonly int Offset = offset;
        public readonly int EndOffset = endOffset;
        public readonly int PointerCount = pointerCount;
    }

    [InlineArray(Capacity)]
    private struct Entries
    {
        private Entry _element;
    }
}
