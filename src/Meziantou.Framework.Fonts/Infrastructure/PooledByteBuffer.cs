using System.Buffers;

namespace Meziantou.Framework.Fonts;

/// <summary>A growing sequence of bytes in an array rented from the shared pool.</summary>
/// <remarks>
/// The array does not come from a <see cref="FontAllocator"/>: the caller limits the number of bytes, for instance to
/// <see cref="FontResourceLimits.MaxFontBytes"/>. Use <see cref="FontByteWriter"/> for storage that counts against the allocation limit.
/// </remarks>
internal sealed class PooledByteBuffer : IDisposable
{
    private byte[] _data = ArrayPool<byte>.Shared.Rent(4096);

    /// <summary>Gets the number of bytes written.</summary>
    public int Length { get; private set; }

    /// <summary>Gets the bytes written.</summary>
    public ReadOnlySpan<byte> Written => _data.AsSpan(0, Length);

    /// <summary>Gets the free space after the bytes written, whose content is unspecified; <see cref="Advance"/> adds its first bytes.</summary>
    /// <param name="minimumLength">The minimum length of the free space.</param>
    public Span<byte> GetSpan(int minimumLength)
    {
        var required = checked(Length + minimumLength);
        if (required > _data.Length)
        {
            var data = ArrayPool<byte>.Shared.Rent((int)Math.Max(required, Math.Min(Array.MaxLength, _data.Length * 2L)));
            Written.CopyTo(data);
            ArrayPool<byte>.Shared.Return(_data);
            _data = data;
        }

        return _data.AsSpan(Length);
    }

    /// <summary>Adds the first bytes of the span returned by <see cref="GetSpan"/>.</summary>
    public void Advance(int count)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(count);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(count, _data.Length - Length);
        Length += count;
    }

    /// <summary>Adds bytes.</summary>
    public void Append(ReadOnlySpan<byte> bytes)
    {
        bytes.CopyTo(GetSpan(bytes.Length));
        Length += bytes.Length;
    }

    public void Dispose()
    {
        ArrayPool<byte>.Shared.Return(_data);
        _data = [];
        Length = 0;
    }
}
