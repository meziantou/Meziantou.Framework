using Meziantou.Framework.Fuzzing;

namespace Meziantou.Framework.WasmEngine.Fuzz;

/// <summary>
/// The default blocks of the shared memories: a large block reserves its capacity and commits it as it grows
/// (<see cref="ReservedSharedMemoryBlock"/>), and behaves as an array of the capacity. The input is a list of operations
/// (grow, write, fill, check) applied to a block and to an array that models it: the block has the length and the bytes
/// of the model after each operation, grows only within its capacity, never shrinks, and its new bytes are zeros. The
/// first byte selects the block: a <see cref="ReservedSharedMemoryBlock"/> of any length and capacity, or the block of a
/// shared <see cref="WasmMemory"/> created by a store, which grows by pages.
/// </summary>
public static class WasmSharedMemoryFuzzTargets
{
    private const int MaxExtraCapacity = 1024 * 1024;

    private static readonly WasmRuntime Runtime = new(new WasmRuntimeOptions { MaxMemorySize = 4 * 1024 * 1024 });

    // The operations (see Run) and their usual arguments
    internal static readonly byte[][] Tokens = FuzzDictionary.Binary("\u0000", "\u0001", "\u0002", "\u0003", "\u0004", "\u0005", "\u0000\u0000\u0001", "\u0000\u0000\u0010", "\u0001ÿÿÿ", "\u0003\u0000\u0000\u0000ÿ", "\u0004\u0000\u0000\u0000ÿÿÿ\u0007", "ÿ");

    private static IEnumerable<(string Name, byte[] Data)> GetSeeds()
    {
        // Mode, capacity (3 bytes) and initial length (3 bytes), then the operations
        yield return ("reserved-grow-write", [0, 0, 0, 0, 16, 0, 0, 0, 0, 16, 2, 15, 0, 0, 42, 5, 0, 0, 32, 2, 255, 255, 1, 7, 5]);
        yield return ("reserved-unaligned", [0, 3, 0, 0, 10, 0, 0, 1, 255, 255, 255, 1, 3, 0, 0, 2, 4, 1, 0, 0, 0, 16, 0, 9, 5]);
        yield return ("reserved-limits", [0, 255, 255, 15, 255, 255, 31, 1, 0, 0, 0, 1, 255, 255, 255, 0, 255, 255, 255, 5]);
        yield return ("memory-pages", [1, 40, 0, 0, 3, 0, 0, 0, 2, 0, 0, 0, 2, 255, 255, 2, 1, 0, 0, 1, 99, 0, 0, 64, 5]);
        yield return ("memory-full", [1, 63, 0, 0, 0, 0, 0, 0, 255, 0, 0, 3, 0, 0, 0, 0, 1, 1, 5]);
    }

    [FuzzTarget("wasm-shared-memory-block")]
    [FuzzSeedSource(nameof(GetSeeds))]
    [FuzzDictionary(nameof(Tokens))]
    internal static void SharedMemoryBlock(ReadOnlySpan<byte> data)
    {
        var mode = FuzzReader.ReadByte(ref data);
        var capacityArgument = ReadUInt24(ref data);
        var initialArgument = ReadUInt24(ref data);
        using var store = Runtime.CreateStore();
        WasmSharedMemoryBlock block;
        WasmMemory? memory = null;
        ulong pageSize;
        if ((mode & 1) == 0)
        {
            var capacity = ReservedSharedMemoryBlock.MinReservedCapacity + (capacityArgument % MaxExtraCapacity);
            var initial = initialArgument % (capacity + 1);
            var reserved = ReservedSharedMemoryBlock.TryCreate(initial, capacity);

            // The platforms that cannot reserve virtual memory use the pinned arrays
            if (reserved is null)
                return;

            block = reserved;
            pageSize = 1;
        }
        else
        {
            // 16 pages (1 MiB) or more are a reserved block, and fewer a pinned array
            var maximum = 1 + (capacityArgument % 64);
            var minimum = initialArgument % (maximum + 1);
            memory = store.CreateMemory(new WasmMemoryType(minimum, maximum, shared: true));
            block = memory.SharedBlock!;
            FuzzAssert.Equal(maximum * WasmMemoryType.PageSize, block.Capacity, "The block has another capacity than the maximum of the memory");
            pageSize = WasmMemoryType.PageSize;
        }

        // The 64-bit atomic accesses are aligned when the address of the memory is (a pinned array is aligned on 8 bytes)
        FuzzAssert.True(block.Address % 8 == 0, $"The address {block.Address} is not aligned");
        var address = block.Address;
        var model = new byte[block.Capacity];
        var length = block.ByteLength;
        CheckBlock(block, model, length);
        while (!data.IsEmpty)
        {
            var operation = FuzzReader.ReadByte(ref data);
            var argument = ReadUInt24(ref data);
            switch (operation % 6)
            {
                case 0:
                case 1:
                {
                    // Grows by a delta (0), or to any length (1), which fails when it is smaller or beyond the capacity
                    var target = operation % 6 == 0 ? length + (argument * pageSize) : argument * pageSize;
                    var expected = target >= length && target <= block.Capacity;
                    var grown = memory is not null && operation % 6 == 0 ? TryGrowMemory(memory, argument, length) : block.TryGrow(target);
                    FuzzAssert.Equal(expected, grown, $"TryGrow({target}) from {length} bytes, with a capacity of {block.Capacity}");
                    if (grown)
                    {
                        length = target;
                    }

                    break;
                }

                case 2:
                    if (length > 0)
                    {
                        var offset = (int)(argument % length);
                        var value = FuzzReader.ReadByte(ref data);
                        block.GetSpan()[offset] = value;
                        model[offset] = value;
                    }

                    break;

                case 3:
                    if (length > 0)
                    {
                        var start = (int)(argument % length);
                        var count = (int)(ReadUInt24(ref data) % (length - (ulong)start + 1));
                        var value = FuzzReader.ReadByte(ref data);
                        block.GetSpan().Slice(start, count).Fill(value);
                        model.AsSpan(start, count).Fill(value);
                    }

                    break;

                case 4:
                    // A copy within the bytes of the memory
                    if (length > 0)
                    {
                        var source = (int)(argument % length);
                        var destination = (int)(ReadUInt24(ref data) % length);
                        var count = (int)Math.Min(length - (ulong)Math.Max(source, destination), ReadUInt24(ref data));
                        block.GetSpan().Slice(source, count).CopyTo(block.GetSpan()[destination..]);
                        model.AsSpan(source, count).CopyTo(model.AsSpan(destination));
                    }

                    break;

                default:
                    CheckBlock(block, model, length);
                    break;
            }

            FuzzAssert.Equal(length, block.ByteLength, "The block has another length");
        }

        FuzzAssert.Equal(address, block.Address, "The address of the block changed");
        if (memory is not null)
        {
            FuzzAssert.Equal(length / WasmMemoryType.PageSize, memory.Size, "The memory has another size than its block");
        }

        CheckBlock(block, model, length);

        // The spans of a block are valid while the block is alive: the memory of a reserved block is released by its finalizer
        GC.KeepAlive(block);
        GC.KeepAlive(memory);
    }

    private static bool TryGrowMemory(WasmMemory memory, ulong delta, ulong length)
    {
        try
        {
            FuzzAssert.Equal(length / WasmMemoryType.PageSize, memory.Grow(delta), "Grow returned another previous size");
            return true;
        }
        catch (WasmAllocationException)
        {
            return false;
        }
    }

    private static void CheckBlock(WasmSharedMemoryBlock block, byte[] model, ulong length)
    {
        var span = block.GetSpan();
        FuzzAssert.Equal((int)length, span.Length, "The span has another length than the block");
        var common = span.CommonPrefixLength(model.AsSpan(0, (int)length));
        FuzzAssert.True(common == span.Length, $"The block has another byte at {common}");
    }

    private static ulong ReadUInt24(ref ReadOnlySpan<byte> data) => FuzzReader.ReadByte(ref data) | ((ulong)FuzzReader.ReadByte(ref data) << 8) | ((ulong)FuzzReader.ReadByte(ref data) << 16);
}
