using System.Runtime.CompilerServices;
using System.Runtime.ExceptionServices;
using System.Runtime.InteropServices;

namespace Meziantou.Framework.Imaging.Internals;

/// <summary>
/// Segmented pixel storage of one frame: rows are contiguous, grouped into row-aligned slabs
/// rented from the pool of the owner's <see cref="AllocationScope"/>; the frame as a whole is not contiguous. Every byte of
/// every slab that a row can expose is zeroed at allocation, and padding between rows is never exposed: a row span contains
/// exactly the visible bytes of that row.
/// </summary>
/// <remarks>
/// <para>
/// Rows are only reachable through an exclusive <see cref="PixelLease"/> (<see cref="AcquireLease"/>), so the slabs cannot be
/// returned to the pool while a caller can still see them.
/// </para>
/// <para>
/// An external storage (<see cref="CreateExternal"/>) has no slab: its rows are in memory the caller owns
/// (<see cref="Image.WrapMemory{TPixel}(Memory{byte}, int, int, int, Action?, ImageConfiguration?)"/>), at a caller stride,
/// and releasing it calls the release callback of the caller instead of returning anything to the pool. It is not charged
/// to the scope.
/// </para>
/// </remarks>
internal sealed class PixelStorage
{
    // Zeroing takes a millisecond for a few tens of megabytes: smaller storages are not worth the workers
    private const long MinBytesForConcurrentClear = 8 * 1024 * 1024;

    private static long s_nextId;

    private readonly PooledBuffer[] _slabs;
    private readonly byte[][]? _slabArrays;
    private readonly int _rowsPerSlab;
    private readonly int _stride;
    private readonly Memory<byte> _externalMemory;
    private readonly nint _externalPointer;
    private readonly long _externalStride;
    private readonly Action? _release;
    private bool _disposed;
    private long _leaseToken;

    private PixelStorage(StorageOwner owner, PixelStorageLayout layout, PooledBuffer[] slabs, long capacity)
    {
        Owner = owner;
        Layout = layout;
        _slabs = slabs;
        var slabArrays = new byte[slabs.Length][];
        for (var i = 0; i < slabs.Length; i++)
        {
            slabArrays[i] = slabs[i].RawBuffer;
        }

        _slabArrays = slabArrays;

        _rowsPerSlab = layout.RowsPerSlab;
        _stride = (int)Math.Min(layout.Stride, int.MaxValue); // only used when a slab holds several rows, where it fits
        RowLength = (int)layout.RowLength;
        CapacityBytes = capacity;
        Id = Interlocked.Increment(ref s_nextId);
    }

    private PixelStorage(StorageOwner owner, PixelStorageLayout layout, Memory<byte> memory, nint pointer, Action? release)
    {
        Owner = owner;
        Layout = layout;
        _slabs = [];
        _rowsPerSlab = layout.Height;
        _externalMemory = memory;
        _externalPointer = pointer;
        _externalStride = layout.Stride;
        _release = release;
        RowLength = (int)layout.RowLength;
        Id = Interlocked.Increment(ref s_nextId);
    }

    /// <summary>Gets a unique, monotonically increasing identifier. Multi-storage leases are acquired in increasing <see cref="Id"/> order.</summary>
    public long Id { get; }

    public StorageOwner Owner { get; }

    public PixelStorageLayout Layout { get; }

    public int Width => Layout.Width;

    public int Height => Layout.Height;

    public int BytesPerPixel => Layout.BytesPerPixel;

    /// <summary>Gets the number of visible bytes per row.</summary>
    public int RowLength { get; }

    /// <summary>Gets the bytes charged for the slabs (sum of their actual rented capacities).</summary>
    public long CapacityBytes { get; }

    public int SlabCount => _slabs.Length;

    /// <summary>Gets a value indicating whether the rows are in memory the caller owns (<see cref="CreateExternal"/>).</summary>
    public bool IsExternal => _slabArrays is null;

    public bool IsDisposed => Volatile.Read(ref _disposed);

    /// <summary>Gets a value indicating whether a lease is active (best effort).</summary>
    public bool IsLeased => LeaseToken != 0;

    /// <summary>Gets or sets the token of the active lease, or 0. Written under the owner lock; read without it for best-effort checks.</summary>
    internal long LeaseToken
    {
        get => Volatile.Read(ref _leaseToken);
        set => Volatile.Write(ref _leaseToken, value);
    }

    internal bool IsDisposedUnsafe => _disposed;

    /// <summary>Acquires the exclusive lease giving access to the rows. Dispose it (in a <see langword="finally"/>, typically with <see langword="using"/>).</summary>
    /// <exception cref="InvalidOperationException">A lease is already active on this storage.</exception>
    /// <exception cref="ObjectDisposedException">The storage or its owner is disposed.</exception>
    public PixelLease AcquireLease() => Owner.AcquireLease(this);

    /// <summary>Releases the slabs. Idempotent.</summary>
    /// <exception cref="InvalidOperationException">A lease is active on this storage; nothing is released.</exception>
    public void Dispose() => Owner.DisposeStorage(this);

    /// <summary>Gets the rented capacity of each slab, for diagnostics.</summary>
    internal int[] GetSlabCapacities()
    {
        var result = new int[_slabs.Length];
        for (var i = 0; i < result.Length; i++)
        {
            result[i] = _slabs[i].Capacity;
        }

        return result;
    }

    /// <summary>Returns the index of the slab holding row <paramref name="y"/>.</summary>
    internal int GetSlabIndex(int y) => y / _rowsPerSlab;

    internal Span<byte> GetRowSpanCore(int y)
    {
        // A storage is never disposed while a lease is active, and the rows are only reachable through a lease
        System.Diagnostics.Debug.Assert(!_disposed, "The rows of a disposed storage were read: its slabs are back in the pool.");
        if ((uint)y >= (uint)Layout.Height)
            ThrowRowOutOfRange(y);

        if (_slabArrays is not { } slabArrays)
            return GetExternalRow(y);

        var slab = y / _rowsPerSlab;
        var rowInSlab = y - (slab * _rowsPerSlab);
        return new Span<byte>(slabArrays[slab], rowInSlab * _stride, RowLength);
    }

    /// <summary>
    /// Copies every slab to a storage of the same layout, padding between rows included: one large copy per slab is faster
    /// than one copy per row (Arm64: 8 MB copied by rows of 7.5 KB takes 45% more cycles).
    /// </summary>
    /// <returns><see langword="false"/> when a storage is external or the layouts differ; nothing is copied then.</returns>
    internal bool TryCopySlabsTo(PixelStorage target)
    {
        if (_slabArrays is not { } source || target._slabArrays is not { } destination || Layout != target.Layout)
            return false;

        var last = source.Length - 1;
        var fullLength = (int)Layout.FullSlabLength;
        for (var i = 0; i < last; i++)
        {
            source[i].AsSpan(0, fullLength).CopyTo(destination[i]);
        }

        source[last].AsSpan(0, (int)Layout.LastSlabLength).CopyTo(destination[last]);
        return true;
    }

    /// <summary>
    /// Gets a value indicating whether a buffer of the caller shares bytes with the rows of this storage or with the gaps
    /// between them: only an external storage can, as the memory of the pool is never exposed.
    /// </summary>
    /// <param name="start">The first byte of the buffer.</param>
    /// <param name="length">The number of bytes of the buffer.</param>
    /// <param name="offset">The number of bytes from the first row to the buffer, when they overlap: it does not change when the memory is moved.</param>
    internal bool Overlaps(ref readonly byte start, long length, out long offset)
    {
        offset = 0;
        if (!IsExternal || length is 0)
            return false;

        // One subtraction of two references: they move together when they are in the same object
        var distance = unsafe(Unsafe.ByteOffset(ref MemoryMarshal.GetReference(GetExternalRow(0)), in start));
        var storageLength = ((Height - 1) * _externalStride) + RowLength;
        if ((nuint)distance >= (nuint)storageLength && (nuint)distance <= (nuint)(nint)(-length))
            return false;

        offset = distance;
        return true;
    }

    /// <summary>Creates a storage over memory the caller owns. Nothing is charged, rented or cleared.</summary>
    /// <param name="owner">The owner.</param>
    /// <param name="layout">The geometry: one slab of every row, at the caller stride (<see cref="PixelStorageLayout.CreateExternal"/>).</param>
    /// <param name="memory">The memory, validated against the layout, or empty when <paramref name="pointer"/> is set.</param>
    /// <param name="pointer">The address of the first row, or 0 for <paramref name="memory"/>.</param>
    /// <param name="release">The callback invoked once the storage is released, or <see langword="null"/>.</param>
    internal static PixelStorage CreateExternal(StorageOwner owner, PixelStorageLayout layout, Memory<byte> memory, nint pointer, Action? release)
        => new(owner, layout, memory, pointer, release);

    private Span<byte> GetExternalRow(int y)
    {
        var offset = y * _externalStride;
        if (_externalPointer != 0)
            return unsafe(new Span<byte>((byte*)_externalPointer + offset, RowLength));

        return _externalMemory.Span.Slice((int)offset, RowLength);
    }

    /// <param name="owner">The owner of the storage.</param>
    /// <param name="layout">The layout of the rows.</param>
    /// <param name="kind">What the storage is charged as.</param>
    /// <param name="reservation">A reservation to draw on, or <see langword="null"/>.</param>
    /// <param name="clear">
    /// <see langword="false"/> when the caller writes every row before anything reads the storage, and disposes of it when
    /// it fails before: the slabs are then not zeroed, unless the rows have padding between them, which nothing writes.
    /// </param>
    /// <param name="maxDegreeOfParallelism">The largest number of workers that zero the slabs of a large storage.</param>
    internal static PixelStorage Create(StorageOwner owner, PixelStorageLayout layout, AllocationKind kind, AllocationReservation? reservation, bool clear = true, int maxDegreeOfParallelism = 1)
    {
        var scope = owner.Scope;
        if (!layout.TryGetCapacity(scope.Pool, out var capacity))
            throw CheckedSizes.CreateOverflowException(scope.Limits);

        // Charge the whole storage before renting anything: an over-limit request rents nothing
        AllocationReservation? ownReservation = null;
        if (reservation is null || reservation.RemainingBytes < capacity)
        {
            ownReservation = scope.Reserve(capacity, kind);
            reservation = ownReservation;
        }

        var slabs = new PooledBuffer[layout.SlabCount];
        var rented = 0;
        try
        {
            if (layout.MaxSlabLength > CheckedSizes.MaxBufferLength)
                throw new ImageResourceLimitException(ImageResourceLimitKind.Width, CheckedSizes.MaxBufferLength / layout.BytesPerPixel, layout.Width);

            var fullLength = (int)layout.FullSlabLength;
            clear |= layout.Stride != layout.RowLength;
            var clearsConcurrently = clear && maxDegreeOfParallelism > 1 && slabs.Length > 1 && capacity >= MinBytesForConcurrentClear;
            if (clearsConcurrently)
            {
                clear = false;
            }

            for (; rented < slabs.Length - 1; rented++)
            {
                slabs[rented] = reservation.Rent(fullLength, clear);
            }

            slabs[rented] = reservation.Rent((int)layout.LastSlabLength, clear);
            rented++;
            if (clearsConcurrently)
            {
                RowBands.RunParallelInItemOrder(slabs.Length, maxDegreeOfParallelism, (i, _) => slabs[i].Span.Clear());
            }

            return new PixelStorage(owner, layout, slabs, capacity);
        }
        catch
        {
            for (var i = 0; i < rented; i++)
            {
                try
                {
                    slabs[i].Dispose();
                }
                catch (Exception)
                {
                    // An allocator that fails to take a slab back: the others are returned, and the first failure goes on
                }
            }

            throw;
        }
        finally
        {
            ownReservation?.Dispose();
        }
    }

    /// <summary>Marks the storage disposed. Called under the owner lock.</summary>
    internal void MarkDisposed() => Volatile.Write(ref _disposed, value: true);

    /// <summary>Returns the slabs to the pool. Called once, after <see cref="MarkDisposed"/>, when no lease is active.</summary>
    internal void ReleaseSlabs()
    {
        // The memory of an external storage, which has no slab, goes back to the caller
        _release?.Invoke();

        // The allocator of the caller may throw: every slab is returned before the first exception goes on
        ExceptionDispatchInfo? exception = null;
        foreach (var slab in _slabs)
        {
            try
            {
                slab.Dispose();
            }
            catch (Exception ex)
            {
                exception ??= ExceptionDispatchInfo.Capture(ex);
            }
        }

        exception?.Throw();
    }

    [DoesNotReturn]
    private static void ThrowRowOutOfRange(int y)
        => throw new ArgumentOutOfRangeException(nameof(y), y, "The row index is out of range.");
}
