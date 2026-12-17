using System.ComponentModel;
using Meziantou.Framework.WebPlatform.Dom;
using Meziantou.Framework.WebPlatform.Scripting;

namespace Meziantou.Framework.WebPlatform.WebGpu;

/// <summary>
/// A buffer: a block of memory used by the commands (vertices, indices, uniforms, storage, copies). A buffer created with
/// <see cref="GpuBufferUsage.MapRead"/> or <see cref="GpuBufferUsage.MapWrite"/> is read or written by .NET code or by the
/// scripts once mapped by <see cref="MapAsync"/>.
/// </summary>
/// <seealso href="https://gpuweb.github.io/gpuweb/#gpubuffer"/>
[IdlInterface("GPUBuffer", "https://gpuweb.github.io/gpuweb/#gpubuffer")]
public sealed class GpuBuffer : GpuObjectBase
{
    private const string DetachKey = "WebGPUBufferMapping";

    // The mapping (https://gpuweb.github.io/gpuweb/#dom-gpubuffer-mapping-slot): the data of the mapped range, and the
    // ArrayBuffers returned by getMappedRange()
    private byte[]? _mappingData;
    private ulong _mappingOffset;
    private bool _mappingWrites;
    private readonly List<MappedRange> _mappedRanges = [];
    private TaskCompletionSource? _pendingMap;
    private bool _destroyed;

    private GpuBuffer(GpuDevice device, string? label, ulong size, uint usage)
        : base(device, label)
    {
        Size = size;
        Usage = usage;
    }

    /// <summary>The memory of the buffer, or null when the buffer is invalid.</summary>
    internal GpuBackendBuffer? Storage { get; private set; }

    internal bool IsDestroyed => _destroyed;

    /// <summary>Whether the buffer is mapped or has a pending map: it cannot be used by a submitted command buffer.</summary>
    internal bool IsMappedOrPending => _mappingData is not null || _pendingMap is not null;

    /// <summary>Gets the size of the buffer in bytes.</summary>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#dom-gpubuffer-size"/>
    [IdlMember("size", "https://gpuweb.github.io/gpuweb/#dom-gpubuffer-size")]
    public ulong Size { get; }

    /// <summary>Gets the usages of the buffer (<see cref="GpuBufferUsage"/>).</summary>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#dom-gpubuffer-usage"/>
    [IdlMember("usage", "https://gpuweb.github.io/gpuweb/#dom-gpubuffer-usage")]
    public uint Usage { get; }

    /// <summary>Gets the map state of the buffer.</summary>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#dom-gpubuffer-mapstate"/>
    [IdlMember("mapState", "https://gpuweb.github.io/gpuweb/#dom-gpubuffer-mapstate")]
    public GpuBufferMapState MapState => _mappingData is not null ? GpuBufferMapState.Mapped : _pendingMap is not null ? GpuBufferMapState.Pending : GpuBufferMapState.Unmapped;

    // https://gpuweb.github.io/gpuweb/#dom-gpudevice-createbuffer
    internal static GpuBuffer Create(GpuDevice device, GpuBufferDescriptor descriptor)
    {
        var buffer = new GpuBuffer(device, descriptor.Label, descriptor.Size, descriptor.Usage);
        if (descriptor.MappedAtCreation)
        {
            if (descriptor.Size % 4 != 0)
                throw new RangeErrorException("The size of a buffer mapped at creation must be a multiple of 4.");

            // The mapping is allocated even for an invalid buffer: an implementation limit of its size, the maxBufferSize
            // limit of the device (the allocation of a larger buffer fails, https://gpuweb.github.io/gpuweb/#initialize-an-active-buffer-mapping)
            if (descriptor.Size > (ulong)Array.MaxLength || descriptor.Size > device.Limit(GpuLimit.MaxBufferSize))
                throw new RangeErrorException("The buffer is too large to be mapped.");
        }

        var error = Validate(device, descriptor);
        if (error is not null)
        {
            device.ValidationError(error);
            buffer.Invalidate();
        }
        else if (!device.IsLost)
        {
            buffer.Storage = device.Backend.CreateBuffer(descriptor.Size);
            if (buffer.Storage is null)
            {
                device.OutOfMemoryError($"The memory of the buffer ({descriptor.Size} bytes) cannot be allocated.");
                buffer.Invalidate();
            }
        }
        else
        {
            buffer.Invalidate();
        }

        if (descriptor.MappedAtCreation)
        {
            buffer._mappingData = new byte[descriptor.Size];
            buffer._mappingOffset = 0;
            buffer._mappingWrites = true;
        }

        return buffer;
    }

    private static string? Validate(GpuDevice device, GpuBufferDescriptor descriptor)
    {
        var usage = descriptor.Usage;
        if (usage == 0)
            return "The usage of a buffer must not be 0.";

        if ((usage & ~0x3FFu) != 0)
            return $"The usage of the buffer (0x{usage:X}) contains unknown flags.";

        if ((usage & GpuBufferUsage.MapRead) != 0 && (usage & ~(GpuBufferUsage.MapRead | GpuBufferUsage.CopyDst)) != 0)
            return "A buffer with the MAP_READ usage can only have the COPY_DST usage.";

        if ((usage & GpuBufferUsage.MapWrite) != 0 && (usage & ~(GpuBufferUsage.MapWrite | GpuBufferUsage.CopySrc)) != 0)
            return "A buffer with the MAP_WRITE usage can only have the COPY_SRC usage.";

        if (descriptor.Size > device.Limit(GpuLimit.MaxBufferSize))
            return $"The size of the buffer ({descriptor.Size}) exceeds the maxBufferSize limit ({device.Limit(GpuLimit.MaxBufferSize)}).";

        return null;
    }

    /// <summary>Maps a range of the buffer: once the task completes, <see cref="GetMappedRange"/> returns its data.</summary>
    /// <param name="mode">Whether the buffer is read (<see cref="GpuMapMode.Read"/>) or written (<see cref="GpuMapMode.Write"/>).</param>
    /// <param name="offset">The offset of the range in bytes, a multiple of 8.</param>
    /// <param name="size">The size of the range in bytes, a multiple of 4 (the rest of the buffer by default).</param>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#dom-gpubuffer-mapasync"/>
    [IdlMember("mapAsync", "https://gpuweb.github.io/gpuweb/#dom-gpubuffer-mapasync")]
    public Task MapAsync(uint mode, ulong offset = 0, ulong? size = null)
    {
        var global = Device.Global;

        // A buffer that is mapped or has a pending map rejects at once: the promise is already rejected when it is returned
        if (MapState != GpuBufferMapState.Unmapped)
        {
            var message = _pendingMap is not null ? "The buffer already has a pending map." : "The buffer is already mapped.";
            Device.ValidationError(message);
            return Task.FromException(new DomException(message, "OperationError"));
        }

        // The map is pending until the device timeline validates it: a failed validation rejects it in a task
        // (https://gpuweb.github.io/gpuweb/#dom-gpubuffer-mapasync)
        var pending = new TaskCompletionSource();
        _pendingMap = pending;
        var rangeSize = size ?? (offset <= Size ? Size - offset : 0);

        // A lost device rejects the map with an AbortError, before the validation of the buffer
        if (Device.IsLost)
            return FailPendingMap(global, pending, new DomException("The device of the buffer is lost.", "AbortError"), validationError: null);

        var error = ValidateMap(mode, offset, size, rangeSize);
        if (error is not null)
            return FailPendingMap(global, pending, new DomException(error, "OperationError"), validationError: error);

        global.QueueGlobalTask(() =>
        {
            if (_pendingMap != pending)
                return;

            _pendingMap = null;
            if (Device.IsLost || _destroyed)
            {
                pending.TrySetException(new DomException("The device of the buffer is lost.", "AbortError"));
                return;
            }

            var data = new byte[rangeSize];
            Storage?.Read(offset, data);
            _mappingData = data;
            _mappingOffset = offset;
            _mappingWrites = (mode & GpuMapMode.Write) != 0;
            pending.TrySetResult();
        });
        return pending.Task;
    }

    private string? ValidateMap(uint mode, ulong offset, ulong? size, ulong rangeSize)
    {
        if (_destroyed)
            return "The buffer is destroyed.";

        if (!IsValid)
            return "The buffer is invalid.";

        if (offset % 8 != 0)
            return $"The offset ({offset}) must be a multiple of 8.";

        if (rangeSize % 4 != 0)
            return $"The size ({rangeSize}) must be a multiple of 4.";

        if (offset > Size || (size is not null && rangeSize > Size - offset))
            return $"The range ({offset}, {rangeSize}) is out of the bounds of the buffer ({Size}).";

        if (mode is not (GpuMapMode.Read or GpuMapMode.Write))
            return "The mode must be either READ or WRITE.";

        if (mode == GpuMapMode.Read && (Usage & GpuBufferUsage.MapRead) == 0)
            return "The buffer does not have the MAP_READ usage.";

        if (mode == GpuMapMode.Write && (Usage & GpuBufferUsage.MapWrite) == 0)
            return "The buffer does not have the MAP_WRITE usage.";

        return null;
    }

    private Task FailPendingMap(GlobalScope global, TaskCompletionSource pending, DomException exception, string? validationError)
    {
        if (validationError is not null)
        {
            Device.ValidationError(validationError);
        }

        global.QueueGlobalTask(() =>
        {
            // unmap() cancelled the map: it rejects it with an AbortError
            if (_pendingMap != pending)
                return;

            _pendingMap = null;
            pending.TrySetException(exception);
        });
        return pending.Task;
    }

    /// <summary>
    /// Returns an <c>ArrayBuffer</c> of a range of the mapped data (see <see cref="GetMappedRangeMemory"/> for .NET code). It is
    /// detached by <see cref="Unmap"/>.
    /// </summary>
    /// <param name="offset">The offset of the range in the buffer, a multiple of 8.</param>
    /// <param name="size">The size of the range, a multiple of 4 (the rest of the mapped range by default).</param>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#dom-gpubuffer-getmappedrange"/>
    [IdlMember("getMappedRange", "https://gpuweb.github.io/gpuweb/#dom-gpubuffer-getmappedrange")]
    [EditorBrowsable(EditorBrowsableState.Never)]
    public object GetMappedRange(ulong offset = 0, ulong? size = null)
    {
        var (start, length) = ValidateMappedRange(offset, size);
        var data = new byte[length];
        _mappingData.AsSpan(start, length).CopyTo(data);
        var source = JsBufferSource.CreateDetachable(data, DetachKey);
        _mappedRanges.Add(new MappedRange(start, length, source, null));
        return source;
    }

    /// <summary>
    /// Returns a range of the mapped data, which .NET code reads or writes until <see cref="Unmap"/> (the .NET counterpart of
    /// <see cref="GetMappedRange"/>).
    /// </summary>
    /// <param name="offset">The offset of the range in the buffer, a multiple of 8.</param>
    /// <param name="size">The size of the range, a multiple of 4 (the rest of the mapped range by default).</param>
    [NotInIdl("The .NET counterpart of getMappedRange()")]
    public Memory<byte> GetMappedRangeMemory(ulong offset = 0, ulong? size = null)
    {
        var (start, length) = ValidateMappedRange(offset, size);
        var data = new byte[length];
        _mappingData.AsSpan(start, length).CopyTo(data);
        _mappedRanges.Add(new MappedRange(start, length, null, data));
        return data;
    }

    // https://gpuweb.github.io/gpuweb/#dom-gpubuffer-getmappedrange: the content timeline checks
    private (int Start, int Length) ValidateMappedRange(ulong offset, ulong? size)
    {
        if (_mappingData is null)
            throw new DomException("The buffer is not mapped.", "OperationError");

        var mappedEnd = _mappingOffset + (ulong)_mappingData.Length;
        var rangeSize = size ?? (offset <= Size ? Size - offset : 0);
        if (offset % 8 != 0)
            throw new DomException($"The offset ({offset}) must be a multiple of 8.", "OperationError");

        if (rangeSize % 4 != 0)
            throw new DomException($"The size ({rangeSize}) must be a multiple of 4.", "OperationError");

        if (offset < _mappingOffset || offset > mappedEnd || rangeSize > mappedEnd - offset)
            throw new DomException($"The range ({offset}, {rangeSize}) is out of the mapped range.", "OperationError");

        var start = (int)(offset - _mappingOffset);
        var length = (int)Math.Min(rangeSize, (ulong)_mappingData.Length - (ulong)start);
        foreach (var range in _mappedRanges)
        {
            if (start < range.Start + range.Length && range.Start < start + length)
                throw new DomException("The range overlaps a range returned by getMappedRange().", "OperationError");
        }

        return (start, length);
    }

    /// <summary>Unmaps the buffer: the written data is stored in the buffer, and the ranges returned by <see cref="GetMappedRange"/> are detached.</summary>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#dom-gpubuffer-unmap"/>
    [IdlMember("unmap", "https://gpuweb.github.io/gpuweb/#dom-gpubuffer-unmap")]
    public void Unmap() => UnmapCore();

    /// <summary>Destroys the buffer: it is unmapped, and its use by a submitted command buffer is an error.</summary>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#dom-gpubuffer-destroy"/>
    [IdlMember("destroy", "https://gpuweb.github.io/gpuweb/#dom-gpubuffer-destroy")]
    public void Destroy()
    {
        UnmapCore();
        if (!_destroyed)
        {
            _destroyed = true;
            Storage?.Release();
        }
    }

    internal void OnDeviceLost() => UnmapCore();

    private void UnmapCore()
    {
        if (_pendingMap is { } pending)
        {
            _pendingMap = null;
            var global = Device.Global;
            global.QueueGlobalTask(() => pending.TrySetException(new DomException("The buffer was unmapped before the map completed.", "AbortError")));
        }

        if (_mappingData is not { } data)
            return;

        foreach (var range in _mappedRanges)
        {
            if (range.Source is { } source)
            {
                if (_mappingWrites && !source.IsDetachedByHost)
                {
                    source.Bytes.Span[..Math.Min(range.Length, source.Bytes.Length)].CopyTo(data.AsSpan(range.Start));
                }

                source.DetachByHost();
            }
            else if (_mappingWrites && range.Memory is { } memory)
            {
                memory.CopyTo(data.AsSpan(range.Start));
            }
        }

        if (_mappingWrites && !_destroyed && !Device.IsLost)
        {
            Storage?.Write(_mappingOffset, data);
        }

        _mappedRanges.Clear();
        _mappingData = null;
    }

    private sealed record MappedRange(int Start, int Length, JsBufferSource? Source, byte[]? Memory);
}
