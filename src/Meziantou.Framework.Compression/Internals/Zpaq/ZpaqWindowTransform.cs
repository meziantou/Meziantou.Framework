using System.Diagnostics.CodeAnalysis;

namespace Meziantou.Framework.Compression.Internals.Zpaq;

/// <summary>
/// The output of a LZ77 transform. The content is written as it is decoded, or once the segment is complete when the x86
/// filter follows.
/// </summary>
internal abstract class ZpaqWindowTransform : ZpaqTransform
{
    private const int MinCapacity = 64 * 1024;

    // The length of M, a power of two. The array grows up to it: many blocks are much smaller than their memory
    private readonly int _maxLength;
    private readonly bool _x86;
    private byte[] _window = [];

    // The position in the output. In the window, it wraps around
    private uint _position;
    private uint _copyDistance;
    private uint _copyLength;
    private int _filteredLength;
    private int _filteredPosition;

    protected ZpaqWindowTransform(int memoryBits, bool x86)
    {
        _maxLength = 1 << memoryBits;
        _x86 = x86;
    }

    public sealed override bool IsSuspended => _copyLength > 0 || _filteredPosition < _filteredLength;

    /// <summary>Gets the number of bytes that can be written now.</summary>
    protected int GetAvailableLength(Span<byte> output, int written) => _x86 ? int.MaxValue : output.Length - written;

    /// <summary>Resets the state of the codes.</summary>
    protected abstract void Reset();

    public sealed override void Complete(Span<byte> output, ref int written)
    {
        if (_x86)
        {
            _filteredLength = (int)_position;
            _filteredPosition = 0;
            ZpaqX86Filter.Decode(_window.AsSpan(0, _filteredLength));
        }

        _position = 0;
        Reset();
        Resume(output, ref written);
    }

    public sealed override void Resume(Span<byte> output, ref int written)
    {
        if (_copyLength > 0)
        {
            ContinueCopy(output, ref written);
            return;
        }

        var length = Math.Min(_filteredLength - _filteredPosition, output.Length - written);
        _window.AsSpan(_filteredPosition, length).CopyTo(output[written..]);
        _filteredPosition += length;
        written += length;
    }

    /// <summary>Gets the part of the window to fill with the next bytes of the content, whose length is at most <paramref name="length"/>.</summary>
    protected Span<byte> GetLiterals(int length)
    {
        var start = GetStart(ref length);
        return _window.AsSpan(start, length);
    }

    /// <summary>Writes the bytes that the last call of <see cref="GetLiterals"/> returned, after they are set.</summary>
    protected void WriteLiterals(ReadOnlySpan<byte> literals, Span<byte> output, ref int written)
    {
        _position += (uint)literals.Length;
        if (!_x86)
        {
            literals.CopyTo(output[written..]);
            written += literals.Length;
        }
    }

    /// <summary>Copies a part of the previous content. The transform is suspended when the output has not enough space.</summary>
    protected void Copy(uint distance, uint length, Span<byte> output, ref int written)
    {
        _copyDistance = distance;
        _copyLength = length;
        ContinueCopy(output, ref written);
    }

    private void ContinueCopy(Span<byte> output, ref int written)
    {
        while (_copyLength > 0)
        {
            var length = (int)Math.Min(_copyLength, (uint)GetAvailableLength(output, written));
            if (length is 0)
                return;

            var start = GetStart(ref length);
            var source = (int)((uint)start - _copyDistance) & (_maxLength - 1);
            length = Math.Min(length, _maxLength - source);
            if (source + length > _window.Length)
            {
                // The bytes that are not written yet are zeros
                Array.Resize(ref _window, _maxLength);
            }

            Copy(_window, source, start, length);
            _position += (uint)length;
            _copyLength -= (uint)length;
            if (!_x86)
            {
                _window.AsSpan(start, length).CopyTo(output[written..]);
                written += length;
            }
        }
    }

    /// <summary>Gets the index in the window of the next byte, and limits the length to what follows it.</summary>
    private int GetStart(ref int length)
    {
        if (_x86 && _position == (uint)_maxLength)
            ThrowTooLong();

        var start = (int)(_position & (uint)(_maxLength - 1));
        length = Math.Min(length, _maxLength - start);
        if (length > _window.Length - start)
        {
            Array.Resize(ref _window, (int)Math.Min(_maxLength, Math.Max(Math.Max(MinCapacity, _window.Length * 2L), (long)start + length)));
        }

        return start;
    }

    private static void Copy(byte[] window, int source, int destination, int length)
    {
        // The source can include bytes that the copy writes: they repeat
        while (source < destination && length > destination - source)
        {
            var distance = destination - source;
            window.AsSpan(source, distance).CopyTo(window.AsSpan(destination));
            destination += distance;
            length -= distance;
        }

        window.AsSpan(source, length).CopyTo(window.AsSpan(destination));
    }

    [DoesNotReturn]
    private static void ThrowTooLong() => throw new InvalidDataException("The content of a ZPAQ block is longer than the memory of its transform.");
}
