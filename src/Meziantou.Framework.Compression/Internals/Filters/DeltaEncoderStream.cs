// A port of the delta filter of xz-utils (liblzma/delta), which is in the public domain.
using System.Numerics;
using Meziantou.Framework.Compression.Internals.IO;

namespace Meziantou.Framework.Compression.Internals.Filters;

/// <summary>
/// Applies the delta filter to the data written to the stream, and writes the filtered data to <c>output</c>: the byte
/// <c>distance</c> bytes before it is subtracted from each byte. The stream does not keep data: each write is written to the output.
/// </summary>
internal sealed class DeltaEncoderStream : WriteOnlyStreamBase
{
    private const int BufferSize = 1 << 12;

    private readonly Stream _output;
    private readonly bool _leaveOpen;
    private readonly int _distance;

    /// <summary>The last <see cref="_distance"/> bytes of data, then the data to filter.</summary>
    private readonly byte[] _data;
    private readonly byte[] _filtered = new byte[BufferSize];
    private bool _disposed;

    /// <param name="output">The stream that receives the filtered data.</param>
    /// <param name="distance">The distance, from 1 to 256.</param>
    /// <param name="leaveOpen">Whether to leave <paramref name="output"/> open when the stream is disposed.</param>
    public DeltaEncoderStream(Stream output, int distance, bool leaveOpen)
    {
        ArgumentNullException.ThrowIfNull(output);
        ArgumentOutOfRangeException.ThrowIfLessThan(distance, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(distance, 256);
        _output = output;
        _distance = distance;
        _leaveOpen = leaveOpen;
        _data = new byte[distance + BufferSize];
    }

    public override void Write(ReadOnlySpan<byte> buffer)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        while (!buffer.IsEmpty)
        {
            var count = Math.Min(buffer.Length, BufferSize);
            buffer[..count].CopyTo(_data.AsSpan(_distance));
            Subtract(_data.AsSpan(_distance, count), _data.AsSpan(0, count), _filtered.AsSpan(0, count));
            _data.AsSpan(count, _distance).CopyTo(_data);
            _output.Write(_filtered, 0, count);
            buffer = buffer[count..];
        }
    }

    private static void Subtract(ReadOnlySpan<byte> left, ReadOnlySpan<byte> right, Span<byte> destination)
    {
        var i = 0;
        for (; i <= destination.Length - Vector<byte>.Count; i += Vector<byte>.Count)
        {
            (new Vector<byte>(left[i..]) - new Vector<byte>(right[i..])).CopyTo(destination[i..]);
        }

        for (; i < destination.Length; i++)
        {
            destination[i] = (byte)(left[i] - right[i]);
        }
    }

    public override void Flush() => _output.Flush();

    protected override void Dispose(bool disposing)
    {
        if (disposing && !_disposed)
        {
            _disposed = true;
            if (_leaveOpen)
            {
                _output.Flush();
            }
            else
            {
                _output.Dispose();
            }
        }

        base.Dispose(disposing);
    }
}
