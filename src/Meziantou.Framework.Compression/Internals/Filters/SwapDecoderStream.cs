using System.Buffers;
using System.Buffers.Binary;
using System.Runtime.InteropServices;
using Meziantou.Framework.Compression.Internals.IO;

namespace Meziantou.Framework.Compression.Internals.Filters;

/// <summary>
/// Reverts the Swap2 and Swap4 filters of 7z: the bytes of each unit of 2 or 4 bytes are reversed. The bytes after the last
/// whole unit are unchanged.
/// </summary>
internal sealed class SwapDecoderStream : ReadOnlyStreamBase
{
    private const int BufferSize = 1 << 16;

    private readonly Stream _input;
    private readonly int _unitSize;
    private readonly bool _leaveOpen;
    private byte[] _buffer = ArrayPool<byte>.Shared.Rent(BufferSize);
    private int _start;
    private int _swappedEnd;
    private int _end;
    private bool _endOfInput;
    private bool _disposed;

    /// <param name="input">The filtered data.</param>
    /// <param name="unitSize">The size of a unit: 2 or 4.</param>
    /// <param name="leaveOpen">Whether to leave <paramref name="input"/> open when the stream is disposed.</param>
    public SwapDecoderStream(Stream input, int unitSize, bool leaveOpen)
    {
        if (unitSize is not (2 or 4))
            throw new ArgumentOutOfRangeException(nameof(unitSize));

        _input = input;
        _unitSize = unitSize;
        _leaveOpen = leaveOpen;
    }

    protected override int ReadCore(Span<byte> buffer)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (buffer.IsEmpty)
            return 0;

        while (_start == _swappedEnd && !_endOfInput)
        {
            Swap(_input.Read(PrepareBuffer().Span));
        }

        return Copy(buffer);
    }

    protected override async ValueTask<int> ReadAsyncCore(Memory<byte> buffer, CancellationToken cancellationToken)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (buffer.IsEmpty)
            return 0;

        while (_start == _swappedEnd && !_endOfInput)
        {
            Swap(await _input.ReadAsync(PrepareBuffer(), cancellationToken).ConfigureAwait(false));
        }

        return Copy(buffer.Span);
    }

    /// <summary>Moves the bytes of the incomplete unit to the start of the buffer, and returns the space after them.</summary>
    private Memory<byte> PrepareBuffer()
    {
        var remaining = _end - _swappedEnd;
        _buffer.AsSpan(_swappedEnd, remaining).CopyTo(_buffer);
        _start = _swappedEnd = 0;
        _end = remaining;
        return _buffer.AsMemory(remaining, BufferSize - remaining);
    }

    private void Swap(int read)
    {
        if (read <= 0)
        {
            _endOfInput = true;
            _swappedEnd = _end;
            return;
        }

        _end += read;
        _swappedEnd = _end - (_end % _unitSize);
        var units = _buffer.AsSpan(0, _swappedEnd);
        unsafe
        {
            // The buffer is an array, whose data are aligned for any unit
            if (_unitSize is 2)
            {
                var values = MemoryMarshal.Cast<byte, ushort>(units);
                BinaryPrimitives.ReverseEndianness(values, values);
            }
            else
            {
                var values = MemoryMarshal.Cast<byte, uint>(units);
                BinaryPrimitives.ReverseEndianness(values, values);
            }
        }
    }

    private int Copy(Span<byte> buffer)
    {
        var count = Math.Min(buffer.Length, _swappedEnd - _start);
        _buffer.AsSpan(_start, count).CopyTo(buffer);
        _start += count;
        return count;
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing && !_disposed)
        {
            _disposed = true;
            ArrayPool<byte>.Shared.Return(_buffer);
            _buffer = [];
            if (!_leaveOpen)
            {
                _input.Dispose();
            }
        }

        base.Dispose(disposing);
    }
}
