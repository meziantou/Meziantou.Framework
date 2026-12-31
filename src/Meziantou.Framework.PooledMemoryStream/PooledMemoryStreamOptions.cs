using System.Collections.Immutable;

namespace Meziantou.Framework;

/// <summary>
/// Configures the buffer sizes and pooling behavior used by <see cref="PooledMemoryStream"/>.
/// </summary>
/// <remarks>
/// <para>
/// To benefit from pooling, the stream only ever rents byte arrays in the discrete sizes listed in
/// <see cref="BufferSizes"/> (or, when a contiguous buffer larger than the largest tier is required, a multiple of the
/// largest tier). Arrays of arbitrary sizes are never rented, which keeps the shared pool buckets small and reusable.
/// </para>
/// <para>
/// An instance becomes immutable (frozen) the first time it is used to create a <see cref="PooledMemoryStream"/>;
/// the <see cref="Default"/> instance is always frozen. Setting any property on a frozen instance throws an
/// <see cref="InvalidOperationException"/>. Configure all properties before passing the options to a stream.
/// </para>
/// </remarks>
public sealed class PooledMemoryStreamOptions
{
    private ImmutableArray<int> _bufferSizes = [4 * 1024, 64 * 1024, 1024 * 1024]; // 4 KiB / 64 KiB / 1 MiB
    private long _maxRetainedBytesPerBucket = 16L * 1024 * 1024; // 16 MiB per block size
    private bool _clearOnReturn;
    private bool _frozen;

    // The bucket of the pool for each buffer size, set when an array is returned for the first time
    private PooledBufferPool.Bucket?[]? _buckets;

    /// <summary>
    /// Gets the default options instance (4 KiB / 64 KiB / 1 MiB tiers). This instance is frozen (immutable) and is
    /// shared across all streams that don't specify custom options.
    /// </summary>
    public static PooledMemoryStreamOptions Default { get; } = CreateFrozenDefault();

    /// <summary>Gets a value indicating whether this instance has been frozen and can no longer be modified.</summary>
    public bool IsFrozen => _frozen;

    /// <summary>
    /// Gets or sets the discrete pooled buffer sizes, in bytes, in strictly ascending order (for example
    /// <c>[4096, 131072, 1048576, 10485760]</c>). Small streams use the smallest size and grow through the larger
    /// sizes; the largest size is used for big streams, and contiguous buffers larger than it round up to a multiple
    /// of it. Must contain at least one size. Defaults to <c>[4096, 65536, 1048576]</c>.
    /// </summary>
    public ImmutableArray<int> BufferSizes
    {
        get => _bufferSizes;
        set
        {
            ThrowIfFrozen();
            ValidateBufferSizes(value, nameof(value));
            _bufferSizes = value;
        }
    }

    /// <summary>
    /// Gets or sets the maximum number of bytes retained by the shared pool for each size of <see cref="BufferSizes"/>.
    /// When a returned buffer would exceed this limit, it is left for the garbage collector instead. Defaults to 16 MiB.
    /// </summary>
    /// <remarks>
    /// <para>
    /// The arrays larger than the largest size (contiguous buffers, such as the one of
    /// <see cref="PooledMemoryStream.GetBuffer"/> on a large stream) share one more limit of the same value, whatever
    /// their sizes. The pool therefore retains at most <c>(BufferSizes.Length + 1) * MaxRetainedBytesPerBucket</c> bytes:
    /// 64 MiB with the default options.
    /// </para>
    /// <para>
    /// The pool does not retain this memory forever: after a generation 2 garbage collection, it releases the arrays of
    /// the sizes that were not used for 60 seconds, or 10 seconds when the memory load of the machine is high.
    /// </para>
    /// </remarks>
    public long MaxRetainedBytesPerBucket
    {
        get => _maxRetainedBytesPerBucket;
        set
        {
            ThrowIfFrozen();
            ArgumentOutOfRangeException.ThrowIfNegative(value);
            _maxRetainedBytesPerBucket = value;
        }
    }

    /// <summary>
    /// Gets or sets a value indicating whether buffers are cleared (zeroed) when returned to the pool. This is slower
    /// but ensures previously written data cannot be observed by another stream that later rents the same array.
    /// Defaults to <see langword="false"/>.
    /// </summary>
    /// <remarks>
    /// <para>
    /// An array that <see cref="PooledMemoryStream.GetBuffer"/> returned and that the stream replaced by a larger one is
    /// not cleared: the caller may still read it, so it never goes back to the pool and no other stream can rent it.
    /// </para>
    /// <para>
    /// The members bounded by <see cref="PooledMemoryStream.Length"/> never expose unwritten bytes, and
    /// <see cref="PooledMemoryStream.GetBuffer"/> zeroes the region past <see cref="PooledMemoryStream.Length"/>
    /// before handing the array out (except the bytes the caller wrote there through the array of an earlier call), so it
    /// cannot surface data left by an unrelated stream either. The one region
    /// that stays uninitialized is the span returned by the <see cref="System.Buffers.IBufferWriter{T}"/> members,
    /// which is the usual contract for a buffer writer.
    /// </para>
    /// <para>
    /// The pool is process-wide and clearing happens on return, so this setting governs the data this stream hands
    /// back to other streams. It does not clean the arrays this stream rents from them.
    /// </para>
    /// </remarks>
    public bool ClearOnReturn
    {
        get => _clearOnReturn;
        set
        {
            ThrowIfFrozen();
            _clearOnReturn = value;
        }
    }

    /// <summary>Freezes the instance so it can no longer be modified. Called when a stream is created. Idempotent.</summary>
    internal void Freeze()
    {
        // Do not write to the shared instance for each stream: the threads that create streams would slow each other down
        if (!_frozen)
            _frozen = true;
    }

    internal byte[] RentArray(int size)
    {
        var index = GetBufferSizeIndex(size);
        var buckets = _buckets;
        if (buckets is not null && (uint)index < (uint)buckets.Length && buckets[index] is { } bucket)
            return bucket.Rent();

        return PooledBufferPool.Shared.Rent(size, IsOversized(size));
    }

    internal void ReturnArray(byte[] array)
    {
        var index = GetBufferSizeIndex(array.Length);
        var buckets = _buckets;
        if (buckets is not null && (uint)index < (uint)buckets.Length && buckets[index] is { } bucket)
        {
            if (_clearOnReturn)
                Array.Clear(array);

            bucket.Return(array, _maxRetainedBytesPerBucket);
            return;
        }

        ReturnArraySlow(array, index);
    }

    private void ReturnArraySlow(byte[] array, int index)
    {
        PooledBufferPool.Shared.Return(array, IsOversized(array.Length), _maxRetainedBytesPerBucket, _clearOnReturn);

        // The pool does not need a bucket for the arrays it never keeps
        if (index >= 0 && array.Length <= _maxRetainedBytesPerBucket)
        {
            // Two threads can do it at the same time. They set the same buckets, and one that is lost is set again later.
            var buckets = _buckets ??= new PooledBufferPool.Bucket?[_bufferSizes.Length];
            Volatile.Write(ref buckets[index], PooledBufferPool.Shared.GetOrAddBucket(array.Length));
        }
    }

    // Returns -1 for the oversized arrays
    private int GetBufferSizeIndex(int size)
    {
        var sizes = _bufferSizes.AsSpan();
        for (var i = 0; i < sizes.Length; i++)
        {
            if (sizes[i] == size)
                return i;
        }

        return -1;
    }

    /// <summary>
    /// Returns the discrete array size to use for a new block, given the total capacity already allocated by the
    /// stream. Small streams use the smallest tier; larger streams escalate through the tiers to bound the number of
    /// segments.
    /// </summary>
    internal int GetBlockSize(long currentCapacity)
    {
        var sizes = _bufferSizes;
        for (var i = 0; i < sizes.Length - 1; i++)
        {
            if (currentCapacity < sizes[i + 1])
                return sizes[i];
        }

        return sizes[^1];
    }

    /// <summary>
    /// Returns the block size to use when reserving <paramref name="remaining"/> more bytes of capacity: the largest
    /// tier that fits, or the smallest tier when less than that is left. Reservations are composed of several blocks
    /// rather than rounded up to a single larger tier, which keeps the over-allocation below the smallest tier.
    /// </summary>
    internal int GetReservationBlockSize(long remaining)
    {
        var sizes = _bufferSizes;
        for (var i = sizes.Length - 1; i >= 0; i--)
        {
            if (remaining >= sizes[i])
                return sizes[i];
        }

        return sizes[0];
    }

    /// <summary>
    /// Returns a discrete array size that is at least <paramref name="minimumSize"/> bytes. The result is one of the
    /// configured tiers, or a multiple of the largest tier when a single contiguous buffer larger than the largest
    /// tier is required (e.g. <c>GetSpan</c> with a big hint, or <c>GetBuffer</c> on a large stream).
    /// </summary>
    internal int GetContiguousBlockSize(int minimumSize)
    {
        var sizes = _bufferSizes;
        for (var i = 0; i < sizes.Length; i++)
        {
            if (minimumSize <= sizes[i])
                return sizes[i];
        }

        // Larger than the largest tier: round up to a multiple of it so the size stays discrete and poolable.
        // Computed in long: "minimumSize + largest - 1" overflows int once minimumSize approaches Array.MaxLength,
        // which made 'multiples' negative or zero and handed a bogus length to Rent. The 'checked' on the multiply
        // never caught it, because the addition had already wrapped.
        ArgumentOutOfRangeException.ThrowIfGreaterThan(minimumSize, Array.MaxLength);

        var largest = sizes[^1];
        var multiples = ((long)minimumSize + largest - 1) / largest;
        var size = multiples * largest;

        // A rounded-up size can pass Array.MaxLength even when minimumSize itself fits. Clamp instead of failing:
        // an Array.MaxLength array still satisfies the request.
        return size > Array.MaxLength ? Array.MaxLength : (int)size;
    }

    /// <summary>
    /// Indicates whether an array is larger than the largest tier. The pool applies a common limit to these arrays, as
    /// they can have many different sizes.
    /// </summary>
    internal bool IsOversized(int size) => size > _bufferSizes[^1];

    /// <summary>
    /// Returns the size of the region <see cref="System.Buffers.IBufferWriter{T}"/> hands out, given the free space of the block.
    /// The blocks can be much larger than the largest tier, and the whole region is considered as written to.
    /// </summary>
    internal int GetWriterRegionSize(int needed, int available) => Math.Min(available, Math.Max(needed, _bufferSizes[^1]));

    /// <summary>
    /// Returns the number of bytes to copy at once out of a block that contains <paramref name="available"/> bytes. The blocks
    /// can be much larger than the largest tier, and copying a whole one would double the memory the stream uses.
    /// </summary>
    internal int GetCopyChunkSize(int available) => Math.Min(available, _bufferSizes[^1]);

    private void ThrowIfFrozen()
    {
        if (_frozen)
            throw new InvalidOperationException("The options cannot be modified after they have been used to create a PooledMemoryStream.");
    }

    private static void ValidateBufferSizes(ImmutableArray<int> sizes, string paramName)
    {
        if (sizes.IsDefaultOrEmpty)
            throw new ArgumentException("At least one buffer size must be specified.", paramName);

        for (var i = 0; i < sizes.Length; i++)
        {
            if (sizes[i] <= 0)
                throw new ArgumentOutOfRangeException(paramName, sizes[i], "Buffer sizes must be greater than 0.");

            if (i > 0 && sizes[i] <= sizes[i - 1])
                throw new ArgumentException("Buffer sizes must be in strictly ascending order.", paramName);
        }
    }

    private static PooledMemoryStreamOptions CreateFrozenDefault()
    {
        var options = new PooledMemoryStreamOptions();
        options.Freeze();
        return options;
    }
}
