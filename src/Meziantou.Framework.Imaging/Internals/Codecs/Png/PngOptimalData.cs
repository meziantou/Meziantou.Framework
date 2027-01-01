using Meziantou.Framework.Imaging.Internals.Deflate;

namespace Meziantou.Framework.Imaging.Internals;

/// <summary>
/// The memory of a datastream compressed with <see cref="OptimalDeflateEncoder"/>, charged to the writer scope, and the
/// datastream itself when it is short enough (<see cref="MaxLength"/>): the encoder is slow, so the trial that measures the
/// datastream keeps it, and it is written without compressing the scanlines again.
/// </summary>
internal sealed class PngOptimalData : IDisposable
{
    /// <summary>The length of the longest datastream that is kept: a longer one is compressed again when it is written.</summary>
    public const int MaxLength = 16 * 1024 * 1024;

    private AllocationCharge? _encoderCharge;
    private PooledBuffer? _buffer;
    private int _length;

    private PngOptimalData(AllocationCharge encoderCharge, PooledBuffer? buffer)
    {
        _encoderCharge = encoderCharge;
        _buffer = buffer;
    }

    /// <summary>Gets the zlib datastream, which is empty when it was not kept.</summary>
    public ReadOnlySpan<byte> Datastream => _buffer is null ? default : _buffer.Span[.._length];

    /// <summary>Gets the memory of the encoder of a datastream, unless it does not fit in the allocation limit: the search goes on without it.</summary>
    /// <param name="scope">The writer scope.</param>
    /// <param name="unfilteredLength">The length of the scanlines to compress.</param>
    /// <param name="maxLength">The length from which the datastream is useless.</param>
    /// <returns>The memory, or <see langword="null"/>.</returns>
    public static PngOptimalData? TryCreate(AllocationScope scope, long unfilteredLength, long maxLength)
    {
        var encoderBytes = OptimalDeflateEncoder.GetMaxMemory(unfilteredLength);
        var available = scope.Limit - scope.LiveBytes - encoderBytes;
        if (available < 0)
            return null;

        var charge = scope.Charge(encoderBytes, AllocationKind.Temporary);
        try
        {
            var keep = maxLength <= MaxLength && scope.GetChargedSize(maxLength) <= available;
            return new PngOptimalData(charge, keep ? scope.Rent((int)maxLength, AllocationKind.Temporary, clear: false) : null);
        }
        catch
        {
            charge.Dispose();
            throw;
        }
    }

    /// <summary>Appends compressed bytes. Nothing is kept once they are longer than the buffer.</summary>
    public void Append(ReadOnlySpan<byte> data)
    {
        if (_buffer is null)
            return;

        if (data.Length > _buffer.Length - _length)
        {
            _buffer.Dispose();
            _buffer = null;
            return;
        }

        data.CopyTo(_buffer.Span[_length..]);
        _length += data.Length;
    }

    /// <summary>Releases the memory of the encoder when the datastream is kept: nothing is compressed any more.</summary>
    public void Complete()
    {
        if (_buffer is not null)
        {
            _encoderCharge?.Dispose();
            _encoderCharge = null;
        }
    }

    public void Dispose()
    {
        _encoderCharge?.Dispose();
        _encoderCharge = null;
        _buffer?.Dispose();
        _buffer = null;
    }
}
