using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace Meziantou.Framework.Imaging.Internals;

/// <summary>
/// An exclusive scoped lease on a <see cref="PixelStorage"/>, the only way to reach its rows.
/// Use it with <see langword="using"/> so that it is released in a <see langword="finally"/> even when a callback throws.
/// Releasing is idempotent: copies of a released lease (and a lease whose storage was re-leased) are inert.
/// </summary>
/// <remarks>Spans returned by a lease are valid only while it is active; the lease being a ref struct keeps it on the stack.</remarks>
internal ref struct PixelLease
{
    private PixelStorage? _storage;

    internal PixelLease(PixelStorage storage, long token)
    {
        _storage = storage;
        Token = token;
    }

    /// <summary>Gets a value indicating whether the lease is active.</summary>
    public readonly bool IsActive => _storage is not null && _storage.LeaseToken == Token;

    /// <summary>Gets the leased storage.</summary>
    /// <exception cref="InvalidOperationException">The lease is not active.</exception>
    public readonly PixelStorage Storage => GetActiveStorage();

    public readonly int Width => GetActiveStorage().Width;

    public readonly int Height => GetActiveStorage().Height;

    /// <summary>Gets the number of visible bytes per row.</summary>
    public readonly int RowLength => GetActiveStorage().RowLength;

    internal readonly long Token { get; }

    /// <summary>Gets the visible bytes of a row.</summary>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="y"/> is out of range.</exception>
    /// <exception cref="InvalidOperationException">The lease is not active.</exception>
    public readonly Span<byte> GetRowBytes(int y) => GetActiveStorage().GetRowSpanCore(y);

    /// <summary>Gets the visible pixels of a row.</summary>
    /// <typeparam name="TPixel">The pixel type; its size must be the storage pixel size.</typeparam>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="y"/> is out of range.</exception>
    /// <exception cref="InvalidOperationException">The lease is not active, or <typeparamref name="TPixel"/> does not match the pixel size.</exception>
    public readonly Span<TPixel> GetRow<TPixel>(int y)
        where TPixel : unmanaged
    {
        var storage = GetActiveStorage();
        if (Unsafe.SizeOf<TPixel>() != storage.BytesPerPixel)
            throw new InvalidOperationException($"The pixel type '{typeof(TPixel).Name}' does not match the storage pixel size ({storage.BytesPerPixel} bytes).");

        return unsafe(MemoryMarshal.Cast<byte, TPixel>(storage.GetRowSpanCore(y)));
    }

    /// <summary>Zeroes every visible row.</summary>
    public readonly void Clear()
    {
        var storage = GetActiveStorage();
        for (var y = 0; y < storage.Height; y++)
        {
            storage.GetRowSpanCore(y).Clear();
        }
    }

    /// <summary>Copies the visible rows to another leased storage of the same geometry. Copying a storage onto itself does nothing.</summary>
    /// <exception cref="ArgumentException">The geometries differ.</exception>
    public readonly void CopyTo(scoped in PixelLease destination)
    {
        var source = GetActiveStorage();
        var target = destination.GetActiveStorage();
        if (source.Width != target.Width || source.Height != target.Height || source.BytesPerPixel != target.BytesPerPixel)
            throw new ArgumentException("The destination storage has a different geometry.", nameof(destination));

        if (ReferenceEquals(source, target) || source.TryCopySlabsTo(target))
            return;

        for (var y = 0; y < source.Height; y++)
        {
            source.GetRowSpanCore(y).CopyTo(target.GetRowSpanCore(y));
        }
    }

    /// <summary>Releases the lease. Idempotent.</summary>
    /// <summary>
    /// Copies the rows to a buffer of the caller, which may overlap the memory of an external storage: every row of the
    /// buffer gets the pixels the storage had before the call.
    /// </summary>
    /// <typeparam name="T">The element type of the buffer: bytes, or the pixel type of the storage.</typeparam>
    /// <param name="destination">The buffer, long enough for the rows (validated by the caller).</param>
    /// <param name="stride">The number of elements from a row of the buffer to the next one, at least the length of a row.</param>
    public readonly void CopyRowsTo<T>(Span<T> destination, long stride)
        where T : unmanaged
    {
        var storage = GetActiveStorage();
        var rowLength = storage.RowLength / Unsafe.SizeOf<T>();
        var lastRow = storage.Height - 1;
        var length = ((lastRow * stride) + rowLength) * Unsafe.SizeOf<T>();
        ref var start = ref unsafe(Unsafe.As<T, byte>(ref MemoryMarshal.GetReference(destination)));
        if (!storage.Overlaps(in start, length, out var offset))
        {
            for (var y = 0; y <= lastRow; y++)
            {
                CopyRow(storage, y, destination.Slice(RowStride.GetOffset(y, stride), rowLength));
            }

            return;
        }

        // A row moved to a higher address overlaps its source row and the next ones: those are copied first, from the last
        // one. A row moved to a lower address overlaps its source row and the previous ones. The distance grows or shrinks
        // by the difference of the strides, so each group is a range of rows, and as the rows of each side do not
        // overlap, a row of a group never reaches the source rows of the other group.
        var step = (stride * Unsafe.SizeOf<T>()) - storage.Layout.Stride;
        for (var y = lastRow; y >= 0; y--)
        {
            if (offset + (y * step) > 0)
            {
                CopyRow(storage, y, destination.Slice(RowStride.GetOffset(y, stride), rowLength));
            }
        }

        for (var y = 0; y <= lastRow; y++)
        {
            if (offset + (y * step) <= 0)
            {
                CopyRow(storage, y, destination.Slice(RowStride.GetOffset(y, stride), rowLength));
            }
        }
    }

    private static void CopyRow<T>(PixelStorage storage, int y, Span<T> destination)
        where T : unmanaged
    {
        var row = unsafe(MemoryMarshal.Cast<byte, T>(storage.GetRowSpanCore(y)));
        row.CopyTo(destination);
    }

    public void Dispose()
    {
        var storage = _storage;
        if (storage is null)
            return;

        _storage = null;
        storage.Owner.ReleaseLease(storage, Token);
    }

    private readonly PixelStorage GetActiveStorage()
    {
        var storage = _storage;
        if (storage is null || storage.LeaseToken != Token)
            ThrowNotActive();

        return storage;
    }

    [DoesNotReturn]
    private static void ThrowNotActive() => throw new InvalidOperationException("The pixel lease is no longer active.");
}
