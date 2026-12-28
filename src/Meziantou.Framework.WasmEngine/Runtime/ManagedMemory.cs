using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace Meziantou.Framework.WasmEngine;

/// <summary>
/// A memory. The bytes of a memory that is not shared have the exact size of the memory, and are replaced when it grows.
/// The bytes of the memory of an instance are native memory, until the host asks for them: the operating system gives the
/// zeroed pages of a large block when they are used, so an instance that uses a part of its memory does not pay for the
/// rest, and the GC does not manage the memories of the short-lived instances. The bytes given to the host (<see cref="Data"/>
/// and <see cref="GetSpan"/>) are a pinned .NET array, which stays valid for as long as the host keeps it: the native
/// memory is copied to the array once, and only the engine uses its address (see <see cref="GetEngineSpan"/> and
/// <see cref="Lease"/>). The bytes of a shared memory are a <see cref="WasmSharedMemoryBlock"/> reserved for the maximum size
/// of the memory, which never moves.
/// </summary>
[System.Diagnostics.CodeAnalysis.SuppressMessage("Design", "MA0055:Do not use finalizer", Justification = "The native memory is released when the memory is collected")]
internal sealed unsafe class ManagedMemory : WasmMemory
{
    /// <summary>The maximum number of bytes reserved after a memory that grows (see <see cref="TryGrow"/>).</summary>
    private const ulong MaxSpareBytes = 64 * 1024 * 1024;

    private readonly Lock _growLock = new();
    private ulong _maxByteLength;

    // The part of this memory in the budget of the store that created it, and in the memory usage metric
    private readonly MemoryAllotment _allotment;

    // The array that has the bytes given to the host, or null while the bytes of a memory that is not shared are native
    // memory. The bytes after the size of the memory are zeros, as nothing can write them
    private byte[]? _data;

    // Whether the host read Data, whose length is the size of the memory: the array has no spare bytes when the memory grows
    private bool _isDataRead;

    // The number of leases of the native memory, and what is released when they end (see Lease)
    private int _leaseCount;
    private bool _isReleaseRequested;
    private List<nint>? _replacedNativeMemories;

    // The size of the memory when its native memory was released, or null (see Release)
    private ulong? _releasedByteLength;
    private WasmSharedMemoryBlock? _sharedBlock;
    private ulong _byteLength;

    // The size of the native memory: the bytes after the size of the memory are zeros, as nothing can write them
    private ulong _nativeCapacity;

    private ManagedMemory(ManagedStore? store, WasmMemoryType type, MemoryInfo info, MemoryAllotment allotment, ulong maxByteLength)
    {
        Store = store;
        Type = type;
        Info = info;
        Is64 = info.Is64;
        _allotment = allotment;
        _maxByteLength = maxByteLength;
    }

    /// <summary>
    /// Releases the native memory. The finalizer is suppressed when the bytes are an array or a shared memory block: it would keep
    /// them for one more collection, so the GC could not free the bytes of the unused memories when the .NET heap is full, until
    /// the finalizers run. The finalizer of <see cref="MemoryAllotment"/>, which does not reference the bytes, does the rest.
    /// </summary>
    ~ManagedMemory() => Release();

    /// <summary>The store of a memory that is not shared, or null.</summary>
    public ManagedStore? Store { get; }

    public MemoryInfo Info { get; }

    public override WasmMemoryType Type { get; }

    /// <summary>Whether the addresses are 64-bit (a field: the interpreter reads it at each access).</summary>
    public bool Is64 { get; }

    /// <summary>The address of the first byte (it changes when a memory that is not shared grows).</summary>
    public byte* Base { get; private set; }

    /// <summary>The size in bytes.</summary>
    public ulong ByteLength => _sharedBlock is { } block ? block.ByteLength : _byteLength;

    /// <summary>The size in bytes of a memory that is not shared (the compiled code reads it, see <see cref="IlCompiler"/>).</summary>
    public ulong UnsharedByteLength => _byteLength;

    public override byte[] Data
    {
        get
        {
            if (Info.Shared)
                throw new NotSupportedException("The bytes of a shared memory are a shared memory block (see SharedBlock)");

            return _isDataRead && _data is { } data && (ulong)data.LongLength == _byteLength ? data : CopyToArray(withoutSpareBytes: true);
        }
    }

    public override WasmSharedMemoryBlock? SharedBlock => _sharedBlock;

    public override Span<byte> GetSpan() => Info.Shared ? _sharedBlock!.GetSpan() : (_data ?? CopyToArray(withoutSpareBytes: false)).AsSpan(0, (int)_byteLength);

    internal override Span<byte> GetEngineSpan()
    {
        if (Info.Shared)
            return _sharedBlock!.GetSpan();

        // The span keeps an array alive when another one replaces it
        if (_data is { } data)
            return data.AsSpan(0, (int)_byteLength);

        ObjectDisposedException.ThrowIf(_releasedByteLength is not null, this);
        return new Span<byte>(Base, (int)_byteLength);
    }

    internal override WasmMemoryLease Lease()
    {
        if (Info.Shared)
            return new WasmMemoryLease(this, GetEngineSpan());

        lock (_growLock)
        {
            var bytes = GetEngineSpan();
            _leaseCount++;
            return new WasmMemoryLease(this, bytes);
        }
    }

    internal override void EndLease()
    {
        if (Info.Shared)
            return;

        lock (_growLock)
        {
            _leaseCount--;
            if (_leaseCount > 0)
                return;

            if (_replacedNativeMemories is { } replaced)
            {
                _replacedNativeMemories = null;
                foreach (var address in replaced)
                {
                    NativeMemory.Free((void*)address);
                }
            }

            if (_isReleaseRequested)
            {
                Release();
            }
        }
    }

    /// <summary>Frees a native memory that another block replaces, or keeps it until the end of the leases.</summary>
    private void FreeReplacedNativeMemory(byte* address)
    {
        if (_leaseCount > 0)
        {
            (_replacedNativeMemories ??= []).Add((nint)address);
        }
        else
        {
            NativeMemory.Free(address);
        }
    }

    public override ulong Size => (_releasedByteLength ?? ByteLength) / WasmMemoryType.PageSize;

    /// <summary>Creates a memory.</summary>
    /// <param name="store">The store of the memory.</param>
    /// <param name="info">The type of the memory.</param>
    /// <param name="useNativeMemory">Whether the bytes of a memory that is not shared are native memory until the host asks for them.</param>
    /// <exception cref="WasmAllocationException">The memory cannot be allocated.</exception>
    public static ManagedMemory Create(ManagedStore store, MemoryInfo info, bool useNativeMemory)
    {
        var runtime = store.Runtime;
        var pageLimit = info.Maximum ?? (info.Is64 ? 1UL << 48 : 65536UL);
        var limit = (ulong)Math.Min(runtime.Options.MaxMemorySize, Array.MaxLength);
        var maxByteLength = pageLimit >= limit / WasmMemoryType.PageSize ? limit / WasmMemoryType.PageSize * WasmMemoryType.PageSize : pageLimit * WasmMemoryType.PageSize;
        var initial = info.Minimum > maxByteLength / WasmMemoryType.PageSize ? throw new WasmAllocationException("The memory cannot be larger than " + maxByteLength + " bytes") : info.Minimum * WasmMemoryType.PageSize;
        var type = new WasmMemoryType(info.Minimum, info.Maximum, info.Is64, info.Shared);
        var budget = store.Resources.Memories;
        if (!budget.TryAddObject((long)initial))
            throw new WasmAllocationException("The memories of the store cannot be larger than " + store.Options.MaxTotalMemorySize + " bytes");

        // The allotment owns the part of the budget from now on: its finalizer gives it back when the bytes cannot be allocated
        var memory = new ManagedMemory(info.Shared ? null : store, type, info, new MemoryAllotment(budget, (long)initial, runtime.Telemetry, info.Shared), maxByteLength);
        try
        {
            memory.Allocate(store, initial, useNativeMemory);
        }
        catch (OutOfMemoryException ex)
        {
            throw new WasmAllocationException("The memory of " + initial + " bytes cannot be allocated", ex);
        }

        return memory;
    }

    private void Allocate(ManagedStore store, ulong byteLength, bool useNativeMemory)
    {
        if (Info.Shared)
        {
            var block = (store.Options.SharedMemoryAllocator ?? PinnedArraySharedMemoryBlock.CreateDefault)(byteLength, _maxByteLength);
            if (block.ByteLength < byteLength || block.Capacity < block.ByteLength)
                throw new WasmAllocationException("The shared memory allocator returned a block smaller than the memory");

            // An array has all its bytes
            var allocated = block is PinnedArraySharedMemoryBlock ? block.Capacity : block.ByteLength;
            if (allocated > byteLength && !_allotment.TryGrow((long)(allocated - byteLength)))
                throw new WasmAllocationException("The memories of the store cannot be larger than " + store.Options.MaxTotalMemorySize + " bytes");

            Base = (byte*)block.Address;
            _sharedBlock = block;
            _maxByteLength = Math.Min(_maxByteLength, block.Capacity / WasmMemoryType.PageSize * WasmMemoryType.PageSize);
            _allotment.SetUsage((long)block.Capacity);
            GC.SuppressFinalize(this);
        }
        else if (useNativeMemory && byteLength > 0 && !Info.IsReadByHost)
        {
            store.Options.NativeMemoryAllocating?.Invoke((long)byteLength);
            var native = AllocateNativeMemory(byteLength);
            GC.AddMemoryPressure((long)byteLength);
            _nativeCapacity = byteLength;
            SetBytes(native, byteLength);
            store.AddNativeMemory(this);
        }
        else
        {
            SetData(GC.AllocateArray<byte>(checked((int)byteLength), pinned: true), byteLength);
            GC.SuppressFinalize(this);
        }
    }

    /// <summary>Sets the array of the bytes, which can have spare bytes after the memory.</summary>
    private void SetData(byte[] data, ulong length)
    {
        _data = data;
        SetBytes((byte*)Unsafe.AsPointer(ref MemoryMarshal.GetArrayDataReference(data)), length);
    }

    private void SetBytes(byte* address, ulong length)
    {
        Base = address;
        Volatile.Write(ref _byteLength, length);
        _allotment.SetUsage((long)length);
    }

    /// <summary>Allocates zeroed bytes: the pages of a large block are zeroed by the operating system when they are used.</summary>
    /// <exception cref="OutOfMemoryException">The memory cannot be allocated.</exception>
    private static byte* AllocateNativeMemory(ulong length) => (byte*)NativeMemory.AllocZeroed(checked((nuint)length));

    /// <summary>
    /// Copies the bytes to the array given to the host, and releases the native memory. The running code reads the address of the
    /// memory again after each call of the host, as when the memory grows.
    /// </summary>
    /// <param name="withoutSpareBytes">Whether the length of the array must be the size of the memory (see <see cref="Data"/>): an array that has spare bytes is copied too.</param>
    [MethodImpl(MethodImplOptions.NoInlining)]
    private byte[] CopyToArray(bool withoutSpareBytes)
    {
        // The threads of the host can read the memory at the same time, while the store does not run
        lock (_growLock)
        {
            _isDataRead |= withoutSpareBytes;
            var existing = _data;
            var length = _byteLength;
            if (existing is not null && (!withoutSpareBytes || (ulong)existing.Length == length))
                return existing;

            ObjectDisposedException.ThrowIf(_releasedByteLength is not null, this);
            var native = Base;
            var data = GC.AllocateUninitializedArray<byte>((int)length, pinned: true);
            new ReadOnlySpan<byte>(native, data.Length).CopyTo(data);
            SetData(data, length);
            if (existing is null)
            {
                FreeReplacedNativeMemory(native);
                GC.RemoveMemoryPressure((long)length);
                Info.IsReadByHost = true;

                // The memory has no native memory anymore, except the one of the leases, which is released at their end
                GC.SuppressFinalize(this);
            }

            GC.KeepAlive(existing);
            return data;
        }
    }

    /// <summary>
    /// Releases the native memory: the store is disposed and does not run code, or the memory is collected. The memory has
    /// no bytes afterwards. The array given to the host stays valid.
    /// </summary>
    public void Release()
    {
        lock (_growLock)
        {
            // There is no address when the allocation failed, or when the memory is already released
            var native = Base;
            if (_data is not null || Info.Shared || native is null)
                return;

            if (_leaseCount > 0)
            {
                _isReleaseRequested = true;
                return;
            }

            var length = _byteLength;
            _releasedByteLength = length;
            SetBytes(null, 0);
            NativeMemory.Free(native);
            GC.RemoveMemoryPressure((long)length);
            _allotment.Release();
            GC.SuppressFinalize(this);
        }
    }

    /// <summary>Grows the memory by <paramref name="delta"/> pages, and returns its previous size in pages, or -1 when it cannot grow (memory.grow).</summary>
    public long TryGrow(ulong delta)
    {
        if (Info.Shared)
        {
            lock (_growLock)
            {
                var size = _sharedBlock!.ByteLength;
                var pages = size / WasmMemoryType.PageSize;
                if (delta == 0)
                    return (long)pages;

                if (delta > (_maxByteLength - size) / WasmMemoryType.PageSize)
                    return -1;

                // The bytes of an array are already in the budget
                var added = _sharedBlock is PinnedArraySharedMemoryBlock ? 0 : (long)(delta * WasmMemoryType.PageSize);
                if (!_allotment.TryGrow(added))
                    return -1;

                var grown = false;
                try
                {
                    grown = _sharedBlock.TryGrow(size + (delta * WasmMemoryType.PageSize));
                }
                finally
                {
                    if (!grown)
                    {
                        _allotment.Remove(added);
                    }
                }

                return grown ? (long)pages : -1;
            }
        }

        var length = _byteLength;
        var previous = length / WasmMemoryType.PageSize;
        if (delta == 0)
            return (long)previous;

        // The store is disposed
        if (_releasedByteLength is not null)
            return -1;

        if (delta > (_maxByteLength - length) / WasmMemoryType.PageSize)
            return -1;

        var newLength = length + (delta * WasmMemoryType.PageSize);
        if (!_allotment.TryGrow((long)(newLength - length)))
            return -1;

        if (_data is null)
        {
            try
            {
                Store?.Options.NativeMemoryAllocating?.Invoke((long)(newLength - length));
            }
            catch
            {
                _allotment.Remove((long)(newLength - length));
                throw;
            }
        }

        try
        {
            GrowTo(length, newLength, spareLength: Math.Min(newLength, MaxSpareBytes));
        }
        catch (OutOfMemoryException)
        {
            try
            {
                GrowTo(length, newLength, spareLength: 0);
            }
            catch (OutOfMemoryException)
            {
                _allotment.Remove((long)(newLength - length));
                return -1;
            }
        }

        OnDataChanged();
        return (long)previous;
    }

    /// <summary>
    /// Grows a memory that is not shared. A memory that grows once likely grows again: the new block has spare bytes, so that the next
    /// growths do not copy it. The pages of the spare bytes are not used until the memory has them.
    /// </summary>
    /// <exception cref="OutOfMemoryException">The bytes cannot be allocated.</exception>
    private void GrowTo(ulong length, ulong newLength, ulong spareLength)
    {
        if (_data is { } data)
        {
            if (newLength > (ulong)data.Length)
            {
                // The length of the array given to the host by Data is the size of the memory
                var capacity = _isDataRead ? newLength : Math.Min(_maxByteLength, newLength + spareLength);
                var newData = GC.AllocateArray<byte>(checked((int)capacity), pinned: true);
                data.AsSpan(0, (int)length).CopyTo(newData);
                data = newData;
            }

            SetData(data, newLength);
            return;
        }

        var native = Base;
        if (newLength > _nativeCapacity)
        {
            var capacity = Math.Min(_maxByteLength, newLength + spareLength);
            native = AllocateNativeMemory(capacity);
            Buffer.MemoryCopy(Base, native, capacity, length);
            lock (_growLock)
            {
                FreeReplacedNativeMemory(Base);
            }

            _nativeCapacity = capacity;
        }

        // Only the difference: adding the whole size at each growth makes the GC run for memory that is released
        GC.AddMemoryPressure((long)(newLength - length));
        SetBytes(native, newLength);
    }

    public override ulong Grow(ulong delta)
    {
        Store?.ThrowIfDisposed();
        var previous = TryGrow(delta);
        if (previous < 0)
            throw new WasmAllocationException("The memory cannot grow");

        return (ulong)previous;
    }

    /// <summary>Grows a shared memory to exactly <paramref name="newSize"/> pages when it is smaller (the threads may grow it concurrently).</summary>
    public override ulong GrowTo(ulong newSize)
    {
        if (!Info.Shared)
            return base.GrowTo(newSize);

        lock (_growLock)
        {
            var size = Size;
            if (size >= newSize)
                return size;

            if (TryGrow(newSize - size) < 0)
                throw new WasmAllocationException("The memory cannot grow");

            return size;
        }
    }

    /// <summary>Returns the address of an access of <paramref name="size"/> bytes, or throws a trap when it is out of bounds.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public byte* GetAddress(ulong address, ulong offset, int size)
    {
        // The size of a memory that is not shared is a field. The field is 0 for a shared memory, whose size is read from its
        // block (other threads and the host can grow it): its accesses take the slow path
        var effective = address + offset;
        var length = _byteLength;
        if (effective < address || effective > length || length - effective < (ulong)size)
            return GetAddressSlow(address, offset, size);

        return Base + effective;
    }

    /// <summary>Returns the address of an access of a shared memory, or throws a trap when it is out of bounds (see <see cref="GetAddress"/>).</summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    private byte* GetAddressSlow(ulong address, ulong offset, int size)
    {
        var effective = address + offset;
        var length = ByteLength;
        if (effective < address || effective > length || length - effective < (ulong)size)
            throw Traps.OutOfBoundsMemory();

        return Base + effective;
    }

    /// <summary>Returns the address of an atomic access: it must be aligned.</summary>
    public byte* GetAtomicAddress(ulong address, ulong offset, int size)
    {
        var pointer = GetAddress(address, offset, size);
        if (((address + offset) & (ulong)(size - 1)) != 0)
            Traps.Throw(Traps.UnalignedAtomic());

        return pointer;
    }

    /// <summary>Checks that the range is in bounds (the bulk memory instructions), and returns its address.</summary>
    public byte* GetRange(ulong address, ulong length)
    {
        var size = ByteLength;
        if (address > size || length > size - address)
            Traps.Throw(Traps.OutOfBoundsMemory());

        return Base + address;
    }

    public override uint AtomicNotify(ulong address, uint count)
    {
        if (!Info.Shared)
            throw new NotSupportedException("The memory is not shared");

        var pointer = GetAtomicAddress(address, 0, 4);
        var notified = AtomicWaiters.Notify((nint)pointer, count);
        GC.KeepAlive(this);
        return notified;
    }

    public override WasmWaitResult AtomicWait(ulong address, long expected, int size, TimeSpan? timeout, WasmWaitSignal? signal = null)
    {
        if (!Info.Shared)
            throw new NotSupportedException("The memory is not shared");

        var pointer = GetAtomicAddress(address, 0, size);
        var result = AtomicWaiters.Wait(pointer, expected, size, timeout, signal);

        // The bytes are freed when the memory is collected: the host may not use it during the wait
        GC.KeepAlive(this);
        return result;
    }

    internal void RaiseDataChanged() => OnDataChanged();
}
