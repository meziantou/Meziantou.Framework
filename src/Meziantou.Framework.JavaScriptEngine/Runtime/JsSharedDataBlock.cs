using System.Buffers;

namespace Meziantou.Framework.JavaScriptEngine;

/// <summary>
/// A Shared Data Block (https://tc39.es/ecma262/#sec-data-blocks): the memory of a SharedArrayBuffer. It can be shared by
/// several engines (agents) running on different threads, e.g. by the structured clone of a SharedArrayBuffer sent to a
/// worker. A growable block never moves, its byte length grows atomically. The bytes are 16-byte aligned (the atomic
/// operations of 64-bit values are aligned).
/// <para>
/// The memory of a block created by <see cref="TryCreate"/> is a managed array allocated once for the maximum byte length
/// on the pinned object heap: the spans, references and memories of the block reference the array, so they keep the memory
/// alive by themselves, even once no SharedArrayBuffer references the block. The memory of a large block created by
/// <see cref="TryCreateReserved"/> is native: see that method for the lifetime of its spans and references.
/// </para>
/// </summary>
public sealed class JsSharedDataBlock
{
    private const int Alignment = 16;

    // A smaller maximum byte length is allocated as a pinned array by TryCreateReserved: a reservation costs system calls,
    // a finalizer and at least a page per block
    private const int MinReservedByteLength = 1024 * 1024;

    private readonly byte[]? _data;
    private readonly int _offset;
    private readonly VirtualMemoryReservation? _reservation;
    private readonly Lock _growLock = new();
    private int _byteLength;
    private ReservedMemoryManager? _memoryManager;

    private JsSharedDataBlock(byte[] data, int offset, nint address, int byteLength, int? maxByteLength)
    {
        _data = data;
        _offset = offset;
        Address = address;
        _byteLength = byteLength;
        MaxByteLength = maxByteLength;
    }

    private JsSharedDataBlock(VirtualMemoryReservation reservation, int byteLength, int maxByteLength)
    {
        _reservation = reservation;
        Address = reservation.Address;
        _byteLength = byteLength;
        MaxByteLength = maxByteLength;
    }

    /// <summary>Gets the byte length ([[ArrayBufferByteLengthData]], read with the seq-cst order).</summary>
    public int ByteLength => Volatile.Read(ref _byteLength);

    /// <summary>Gets the maximum byte length of a growable block, or null for a fixed-length block.</summary>
    public int? MaxByteLength { get; }

    /// <summary>Gets whether the block is growable.</summary>
    public bool IsGrowable => MaxByteLength is not null;

    /// <summary>
    /// Gets the address of the first byte of the block, which never changes: the memory is pinned (or native) and reserved
    /// for the maximum byte length, so that native code can share it (e.g. the memory of a WebAssembly runtime). The address
    /// is valid while the block is alive.
    /// </summary>
    public nint Address { get; }

    /// <summary>
    /// Gets or sets the waiters of another runtime that shares the memory of the block (e.g. a shared WebAssembly memory),
    /// which <c>Atomics.wait</c>, <c>Atomics.waitAsync</c> and <c>Atomics.notify</c> then use instead of the waiter lists of
    /// the engines; <see langword="null"/> (the default) for the waiter lists of the engines. Set it before the
    /// SharedArrayBuffer objects of the block are given to the scripts: the waiters of the engines are not moved.
    /// </summary>
    public JsSharedDataBlockWaiters? Waiters { get; set; }

    /// <summary>CreateSharedByteDataBlock(size): a zeroed block, or null when the memory cannot be allocated.</summary>
    /// <param name="byteLength">The initial byte length.</param>
    /// <param name="maxByteLength">The maximum byte length of a growable block, or null for a fixed-length block.</param>
    public static JsSharedDataBlock? TryCreate(int byteLength, int? maxByteLength)
    {
        if (!TryGetCapacity(byteLength, maxByteLength, out var capacity))
            return null;

        JsEngine.EnsureCurrentCanAllocate(capacity + (Alignment - 1));
        JsEngine.CountCurrentVectorizedWork(capacity);
        return CreatePinned(byteLength, maxByteLength, capacity);
    }

    /// <summary>
    /// Creates a zeroed growable block whose memory is committed as it grows (e.g. the memory of a shared WebAssembly
    /// memory, whose maximum size is often much larger than the memory it uses), or returns null when the memory cannot be
    /// allocated. The block reserves the addresses of its maximum byte length in the virtual memory of the process, so its
    /// address never changes, and only the pages of its byte length use memory. The memory limit of the current engine
    /// counts the maximum byte length, as for <see cref="TryCreate"/>.
    /// <para>
    /// The memory of the block is native, and is freed by the finalizer once the block is not referenced. Unlike the spans
    /// of a block created by <see cref="TryCreate"/>, the spans and references of <see cref="GetSpan"/> and
    /// <see cref="GetReference(int, int)"/> do not keep it alive: keep a reference to the block (or to a SharedArrayBuffer
    /// of the block) while they are used. The <see cref="Memory{T}"/> of <see cref="GetMemory"/> keeps the block alive.
    /// When the platform cannot reserve virtual memory (e.g. the browser), or when the maximum byte length is small, the
    /// block is allocated as by <see cref="TryCreate"/>.
    /// </para>
    /// </summary>
    /// <param name="byteLength">The initial byte length.</param>
    /// <param name="maxByteLength">The maximum byte length.</param>
    public static JsSharedDataBlock? TryCreateReserved(int byteLength, int maxByteLength)
    {
        if (!TryGetCapacity(byteLength, maxByteLength, out var capacity))
            return null;

        JsEngine.EnsureCurrentCanAllocate(capacity + (Alignment - 1));
#pragma warning disable CA2000 // The block owns the reservation: its finalizer releases it once the block is not referenced
        if (capacity >= MinReservedByteLength && VirtualMemoryReservation.TryReserve((nuint)capacity) is { } reservation)
#pragma warning restore CA2000
        {
            // The address of the reservation is aligned on a page, and the committed pages are zeroed by the system
            if (reservation.TryCommit((nuint)byteLength))
            {
                // The limits count the bytes of the pinned array of TryCreate: the reservation counts as much
                JsEngine.CountCurrentNativeAllocation(capacity + (Alignment - 1));
                return new JsSharedDataBlock(reservation, byteLength, maxByteLength);
            }

            reservation.Dispose();
        }

        return CreatePinned(byteLength, maxByteLength, capacity);
    }

    private static bool TryGetCapacity(int byteLength, int? maxByteLength, out int capacity)
    {
        capacity = 0;
        if (byteLength is < 0 or > BinaryDataOperations.MaxByteLength || maxByteLength is < 0 or > BinaryDataOperations.MaxByteLength || byteLength > maxByteLength)
            return false;

        // The array has room to align the first byte of the block
        capacity = Math.Max(maxByteLength ?? byteLength, 1);
        return capacity <= Array.MaxLength - (Alignment - 1);
    }

    private static JsSharedDataBlock? CreatePinned(int byteLength, int? maxByteLength, int capacity)
    {
        byte[] data;
        try
        {
            // The array is pinned, so its address never changes: the alignment of its bytes is computed once. The bytes
            // beyond the byte length are cleared when the block grows.
            data = unsafe(GC.AllocateUninitializedArray<byte>(capacity + (Alignment - 1), pinned: true));
        }
        catch (OutOfMemoryException)
        {
            return null;
        }

        nuint address;
        unsafe
        {
            fixed (byte* pointer = data)
            {
                address = (nuint)pointer;
            }
        }

        var offset = (int)((Alignment - (address % Alignment)) % Alignment);
        data.AsSpan(offset, byteLength).Clear();
        return new JsSharedDataBlock(data, offset, (nint)(address + (nuint)offset), byteLength, maxByteLength);
    }

    /// <summary>
    /// Gets the bytes of the block (its current byte length). The span of a block created by <see cref="TryCreateReserved"/>
    /// does not keep the block alive.
    /// </summary>
    public Span<byte> GetSpan()
    {
        var byteLength = ByteLength;
        if (_data is { } data)
            return data.AsSpan(_offset, byteLength);

        // The first byteLength bytes of the reservation are committed, and the reservation is released only once the
        // block is not referenced
        unsafe
        {
            return new Span<byte>((void*)Address, byteLength);
        }
    }

    /// <summary>Gets a reference to a byte of the block (for the atomic operations); the index is less than the byte length.</summary>
    public ref byte GetReference(int byteIndex) => ref GetReference(byteIndex, byteCount: 1);

    /// <summary>
    /// Gets a reference to the first byte of a range of the block, for an access of <paramref name="byteCount"/> bytes (e.g. an
    /// atomic operation on a 64-bit value); the range is within the byte length. The first byte of the block is 16-byte
    /// aligned, so the alignment of the reference is the alignment of <paramref name="byteIndex"/>. The reference of a block
    /// created by <see cref="TryCreateReserved"/> does not keep the block alive.
    /// </summary>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="byteCount"/> is not positive, or the range is outside the block.</exception>
    public ref byte GetReference(int byteIndex, int byteCount)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(byteCount);
        var byteLength = ByteLength;
        if ((uint)byteIndex > (uint)byteLength || byteCount > byteLength - byteIndex)
            throw new ArgumentOutOfRangeException(nameof(byteIndex));

        if (_data is { } data)
            return ref data[_offset + byteIndex];

        unsafe
        {
            return ref *((byte*)Address + byteIndex);
        }
    }

    /// <summary>
    /// Grows the block (SharedArrayBuffer.prototype.grow): false when the new length is less than the current length or
    /// greater than the maximum byte length, or when the memory cannot be committed. The new bytes are zeroed before the
    /// new length is published.
    /// </summary>
    public bool TryGrow(int newByteLength)
    {
        lock (_growLock)
        {
            var current = _byteLength;
            if (newByteLength == current)
                return true;

            if (newByteLength < current || MaxByteLength is not { } max || newByteLength > max || !TryExtend(current, newByteLength))
                return false;

            Volatile.Write(ref _byteLength, newByteLength);
            return true;
        }
    }

    /// <summary>
    /// Grows the block by <paramref name="deltaByteLength"/> bytes, and returns its previous byte length, atomically (e.g.
    /// the <c>grow(delta)</c> of a shared <c>WebAssembly.Memory</c>: the concurrent calls of several agents each grow the
    /// block by their delta). False when the delta is negative or the new length is greater than the maximum byte length,
    /// or when the memory cannot be committed. The new bytes are zeroed before the new length is published.
    /// </summary>
    /// <param name="deltaByteLength">The number of bytes to add to the block.</param>
    /// <param name="previousByteLength">The byte length of the block before it grew; the current byte length when the block cannot grow.</param>
    public bool TryGrowBy(int deltaByteLength, out int previousByteLength)
    {
        lock (_growLock)
        {
            var current = _byteLength;
            previousByteLength = current;
            if (deltaByteLength == 0)
                return true;

            if (deltaByteLength < 0 || MaxByteLength is not { } max || deltaByteLength > max - current || !TryExtend(current, current + deltaByteLength))
                return false;

            Volatile.Write(ref _byteLength, current + deltaByteLength);
            return true;
        }
    }

    /// <summary>Makes the bytes from <paramref name="current"/> to <paramref name="newByteLength"/> usable and zeroed (under the grow lock).</summary>
    private bool TryExtend(int current, int newByteLength)
    {
        if (_data is { } data)
        {
            data.AsSpan(_offset + current, newByteLength - current).Clear();
            return true;
        }

        // The new pages are zeroed by the system: only the end of the last committed page is cleared
        var reservation = _reservation!;
        var committedEnd = (int)Math.Min(reservation.CommittedByteLength, (nuint)newByteLength);
        if (!reservation.TryCommit((nuint)newByteLength, VirtualMemoryReservation.GetGrowthSpare((nuint)newByteLength)))
            return false;

        if (committedEnd > current)
        {
            unsafe
            {
                new Span<byte>((byte*)Address + current, committedEnd - current).Clear();
            }
        }

        return true;
    }

    /// <summary>Gets the bytes of the block (its current byte length) as a <see cref="Memory{T}"/>, which keeps the memory alive.</summary>
    public Memory<byte> GetMemory()
    {
        var byteLength = ByteLength;
        if (_data is { } data)
            return data.AsMemory(_offset, byteLength);

        var manager = _memoryManager ??= new ReservedMemoryManager(this);
        return manager.GetMemory(byteLength);
    }

    /// <summary>
    /// The memory manager of the <see cref="Memory{T}"/> of a block created by <see cref="TryCreateReserved"/>: the memories
    /// reference it, and it references the block, so they keep the native memory alive. The byte length of a block never
    /// decreases, so a memory created before the block grew stays within the span of the manager.
    /// </summary>
    private sealed class ReservedMemoryManager(JsSharedDataBlock block) : MemoryManager<byte>
    {
        public Memory<byte> GetMemory(int byteLength) => CreateMemory(0, byteLength);

        public override Span<byte> GetSpan() => block.GetSpan();

        public override MemoryHandle Pin(int elementIndex = 0)
        {
            ArgumentOutOfRangeException.ThrowIfNegative(elementIndex);
            ArgumentOutOfRangeException.ThrowIfGreaterThan(elementIndex, block.ByteLength);

            // The handle references the manager (the pinnable), so the memory stays alive until the handle is disposed
            unsafe
            {
                return new MemoryHandle((byte*)block.Address + elementIndex, pinnable: this);
            }
        }

        public override void Unpin()
        {
        }

        protected override void Dispose(bool disposing)
        {
        }
    }
}
