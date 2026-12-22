// A port of the delta filter of xz-utils (liblzma/delta), which is in the public domain.
using System.Runtime.Intrinsics;
using Meziantou.Framework.Compression.Internals.IO;

namespace Meziantou.Framework.Compression.Internals.Filters;

/// <summary>Reverts the delta filter: each byte is added to the byte <c>distance</c> bytes before it.</summary>
internal sealed class DeltaDecoderStream : ReadOnlyStreamBase
{
    private readonly Stream _input;
    private readonly bool _leaveOpen;

    /// <summary>The last bytes of the output, as many as the distance: zeros before the start of the data.</summary>
    private readonly byte[] _history;
    private bool _disposed;

    /// <param name="input">The filtered data.</param>
    /// <param name="distance">The distance, from 1 to 256.</param>
    /// <param name="leaveOpen">Whether to leave <paramref name="input"/> open when the stream is disposed.</param>
    public DeltaDecoderStream(Stream input, int distance, bool leaveOpen)
    {
        ArgumentNullException.ThrowIfNull(input);
        ArgumentOutOfRangeException.ThrowIfLessThan(distance, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(distance, 256);
        _input = input;
        _history = new byte[distance];
        _leaveOpen = leaveOpen;
    }

    protected override int ReadCore(Span<byte> buffer)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        var read = _input.Read(buffer);
        Decode(buffer[..read]);
        return read;
    }

    protected override async ValueTask<int> ReadAsyncCore(Memory<byte> buffer, CancellationToken cancellationToken)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        var read = await _input.ReadAsync(buffer, cancellationToken).ConfigureAwait(false);
        Decode(buffer.Span[..read]);
        return read;
    }

    private void Decode(Span<byte> data)
    {
        var history = _history;
        var distance = history.Length;
        if (data.Length < distance)
        {
            for (var i = 0; i < data.Length; i++)
            {
                data[i] += history[i];
            }

            history.AsSpan(data.Length).CopyTo(history);
            data.CopyTo(history.AsSpan(distance - data.Length));
            return;
        }

        for (var i = 0; i < distance; i++)
        {
            data[i] += history[i];
        }

        Accumulate(data, distance);
        data[^distance..].CopyTo(history);
    }

    /// <summary>Adds to each byte, from <paramref name="distance"/>, the result of the byte <paramref name="distance"/> bytes before it.</summary>
    private static void Accumulate(Span<byte> data, int distance)
    {
        var position = distance;
        if (Vector128.IsHardwareAccelerated && data.Length - position >= Vector128<byte>.Count)
        {
            position = distance >= Vector128<byte>.Count ? AccumulateLongDistance(data, distance) : AccumulateShortDistance(data, distance);
        }

        for (; position < data.Length; position++)
        {
            data[position] += data[position - distance];
        }
    }

    /// <summary>A vector does not overlap the results it depends on.</summary>
    /// <returns>The position of the first byte that is not decoded.</returns>
    private static int AccumulateLongDistance(Span<byte> data, int distance)
    {
        ref var start = ref data[0];
        var position = distance;
        unsafe
        {
            for (; position <= data.Length - Vector128<byte>.Count; position += Vector128<byte>.Count)
            {
                var previous = Vector128.LoadUnsafe(ref start, (nuint)(position - distance));
                (Vector128.LoadUnsafe(ref start, (nuint)position) + previous).StoreUnsafe(ref start, (nuint)position);
            }
        }

        return position;
    }

    /// <summary>
    /// Computes the sums inside each vector, by adding the vector shifted by the distance, then by twice the distance, and so on,
    /// then adds the last results of the previous vector, which are repeated with the period of the distance.
    /// </summary>
    /// <returns>The position of the first byte that is not decoded.</returns>
    private static int AccumulateShortDistance(Span<byte> data, int distance)
    {
        // An index out of the vector gives 0
        Span<byte> indices = stackalloc byte[5 * Vector128<byte>.Count];
        for (var i = 0; i < Vector128<byte>.Count; i++)
        {
            for (var j = 0; j < 4; j++)
            {
                var index = i - (distance << j);
                indices[(j * Vector128<byte>.Count) + i] = index >= 0 ? (byte)index : byte.MaxValue;
            }

            indices[(4 * Vector128<byte>.Count) + i] = (byte)(Vector128<byte>.Count - distance + (i % distance));
        }

        var shift1 = Vector128.Create<byte>(indices);
        var shift2 = Vector128.Create<byte>(indices[Vector128<byte>.Count..]);
        var shift4 = Vector128.Create<byte>(indices[(2 * Vector128<byte>.Count)..]);
        var shift8 = Vector128.Create<byte>(indices[(3 * Vector128<byte>.Count)..]);
        var repeat = Vector128.Create<byte>(indices[(4 * Vector128<byte>.Count)..]);

        // The results before the first vector
        Span<byte> first = stackalloc byte[Vector128<byte>.Count];
        first.Clear();
        data[..distance].CopyTo(first[^distance..]);
        var previous = Vector128.Shuffle(Vector128.Create<byte>(first), repeat);

        ref var start = ref data[0];
        var position = distance;
        unsafe
        {
            for (; position <= data.Length - Vector128<byte>.Count; position += Vector128<byte>.Count)
            {
                var sums = Vector128.LoadUnsafe(ref start, (nuint)position);
                sums += Vector128.ShuffleNative(sums, shift1);
                sums += Vector128.ShuffleNative(sums, shift2);
                sums += Vector128.ShuffleNative(sums, shift4);
                sums += Vector128.ShuffleNative(sums, shift8);
                sums += previous;
                sums.StoreUnsafe(ref start, (nuint)position);
                previous = Vector128.ShuffleNative(sums, repeat);
            }
        }

        return position;
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing && !_disposed)
        {
            _disposed = true;
            if (!_leaveOpen)
            {
                _input.Dispose();
            }
        }

        base.Dispose(disposing);
    }
}
