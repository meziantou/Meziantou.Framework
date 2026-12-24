using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;

namespace Meziantou.Framework.WasmEngine;

/// <summary>
/// The operations that the .NET code of the functions calls (see <see cref="IlCompiler"/>). The values are the bits of
/// the slots (<see cref="Slot.A"/>), as in the interpreter. The methods of the numeric operations have the name of their
/// operation (see <see cref="Op"/>): the compiler finds them by name.
/// </summary>
internal static unsafe class JitOps
{
    /// <summary>Whether the code that is not valid throws (the tests), instead of being interpreted.</summary>
    public static bool ThrowOnInvalidProgram { get; set; }

    // ------------------------------------------------------------------------------------------------------------
    // Control
    // ------------------------------------------------------------------------------------------------------------

    public static Exception UnreachableTrap() => Traps.Unreachable();

    public static ManagedFunction CallRefTarget(object? reference) => (ManagedFunction?)reference ?? throw Traps.NullFunctionReference();

    /// <summary>The function of a table that an indirect call calls: the function of the expected type first, then the subtypes and the traps.</summary>
    /// <remarks>The compiler converts the index of a 32-bit table: <paramref name="address"/> is the index in the table.</remarks>
    public static ManagedFunction CallIndirectTarget(ManagedTable table, ulong address, DefinedType type)
    {
        // A sealed class is tested without the helper of .NET that walks the base classes
        if (address < table.Size && table.Elements[(int)address] is CodeFunction function && ReferenceEquals(function.DefinedType, type))
            return function;

        return Machine.GetIndirectFunction(table, (long)address, type);
    }

    public static ManagedException CreateException(Machine machine, ManagedInstance instance, int tagIndex, Slot[] stack, int start)
    {
        var tag = instance.Tags[tagIndex];
        var count = tag.FunctionType.Parameters.Length;
        var payload = count == 0 ? [] : new Slot[count];
        Array.Copy(stack, start, payload, 0, count);
        return machine.CreateException(tag, payload);
    }

    /// <summary>The exception of a <c>throw_ref</c>.</summary>
    public static ManagedException CheckException(object? reference) => (ManagedException?)reference ?? throw Traps.NullExceptionReference();

    /// <summary>The exception of .NET of a function of a module that is not known to throw exceptions (see <see cref="ModuleInfo.ThrowsExceptions"/>).</summary>
    public static Exception ToThrowException(ManagedException exception) => new WasmThrowException(exception);

    /// <summary>The WebAssembly exception of an exception of .NET, or null.</summary>
    public static ManagedException? GetException(WasmThrowException exception) => exception.Exception as ManagedException;

    /// <summary>The index of the catch clause that handles an exception thrown at <paramref name="pc"/>, in the order of the handlers and of their clauses, or -1.</summary>
    public static int FindClause(CompiledCode code, ManagedInstance instance, int pc, ManagedException? exception) => exception is null ? -1 : Machine.FindClause(code, instance, pc, exception, out _);

    public static Slot[] Payload(ManagedException exception) => exception.Payload;

    // ------------------------------------------------------------------------------------------------------------
    // References and tables
    // ------------------------------------------------------------------------------------------------------------

    public static void CheckNonNull(object? reference)
    {
        if (reference is null)
            throw Traps.NullReference();
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static long RefEq(object? left, object? right) => ReferenceEquals(left, right) || RuntimeTypes.RefEquals(left, right) ? 1 : 0;

    /// <summary>Whether a reference matches the type of a cast or of a test.</summary>
    public static bool IsOfType(object? reference, int heap, DefinedType? type, bool nullable) => RuntimeTypes.Matches(reference, (WasmHeapKind)heap, type, nullable);

    /// <summary><see cref="IsOfType"/> with a struct type: the type of the object is often the expected one.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static bool IsStructOfType(object? reference, DefinedType type, bool nullable)
    {
        if (reference is GcStruct structure)
            return ReferenceEquals(structure.DefinedType, type) || structure.DefinedType.IsSubtypeOf(type);

        return reference is null && nullable;
    }

    /// <summary><see cref="IsOfType"/> with an array type.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static bool IsArrayOfType(object? reference, DefinedType type, bool nullable)
    {
        if (reference is GcArray array)
            return ReferenceEquals(array.DefinedType, type) || array.DefinedType.IsSubtypeOf(type);

        return reference is null && nullable;
    }

    public static Exception CastFailureTrap() => Traps.CastFailure();

    public static object CreateI31(Machine machine, long value) => machine.CreateI31(value);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static long GetI31Signed(object? reference) => ((WasmI31Reference?)reference ?? throw Traps.NullI31Reference()).Value;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static long GetI31Unsigned(object? reference) => GetI31Signed(reference) & 0x7FFF_FFFF;

    /// <remarks>The compiler converts the index of a 32-bit table.</remarks>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static object? TableGet(ManagedTable table, ulong index)
    {
        if (index >= table.Size)
            throw Traps.OutOfBoundsTable();

        return table.Elements[(int)index];
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static void TableSet(ManagedTable table, ulong index, object? value)
    {
        if (index >= table.Size)
            throw Traps.OutOfBoundsTable();

        table.Elements[(int)index] = value;
    }

    // ------------------------------------------------------------------------------------------------------------
    // GC objects
    // ------------------------------------------------------------------------------------------------------------

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static ref FieldSlot StructField(object? reference, int position) => ref ((GcStruct?)reference ?? throw Traps.NullStructureReference()).Fields[position];

    /// <summary>Creates a struct: the compiled code creates and fills the array of its fields.</summary>
    public static object CreateStruct(FieldSlot[] fields, Machine machine, ManagedInstance instance, int type) => machine.CreateStruct(instance.GetObjectType(type), fields);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static GcArray GetArray(object? reference) => (GcArray?)reference ?? throw Traps.NullArrayReference();

    public static object CreateArray(Machine machine, ManagedInstance instance, int type, long length) => machine.CreateArray(instance.GetObjectType(type), Machine.CheckArrayLength((uint)length));

    public static object CreateArrayOfNumbers(Machine machine, ManagedInstance instance, int type, long length, long value)
    {
        var array = machine.CreateArray(instance.GetObjectType(type), Machine.CheckArrayLength((uint)length));
        array.Fill(0, array.Length, new Slot { A = value });
        return array;
    }

    public static object CreateArrayOfReferences(Machine machine, ManagedInstance instance, int type, long length, object? value)
    {
        var array = machine.CreateArray(instance.GetObjectType(type), Machine.CheckArrayLength((uint)length));
        array.Fill(0, array.Length, new Slot { R = value });
        return array;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static long GetArrayLength(object? reference) => GetArray(reference).Length;

    public static void CopyArray(object? destinationReference, long destinationOffset, object? sourceReference, long sourceOffset, long count)
    {
        var destination = GetArray(destinationReference);
        var source = GetArray(sourceReference);
        if ((ulong)(uint)destinationOffset + (uint)count > (ulong)destination.Length || (ulong)(uint)sourceOffset + (uint)count > (ulong)source.Length)
            throw Traps.OutOfBoundsArray();

        destination.CopyFrom(source, (int)sourceOffset, (int)destinationOffset, (int)count);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static ref T Element<T>(T[] elements, long index)
    {
        if ((uint)index >= (uint)elements.Length)
            throw Traps.OutOfBoundsArray();

        return ref elements[(uint)index];
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static long GetByteElement(object? array, long index) => Element(GetArray(array).Bytes, index);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static long GetSByteElement(object? array, long index) => (sbyte)Element(GetArray(array).Bytes, index);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static void SetByteElement(object? array, long index, long value) => Element(GetArray(array).Bytes, index) = (byte)value;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static long GetUInt16Element(object? array, long index) => (ushort)Element(GetArray(array).Shorts, index);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static long GetInt16Element(object? array, long index) => Element(GetArray(array).Shorts, index);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static void SetInt16Element(object? array, long index, long value) => Element(GetArray(array).Shorts, index) = (short)value;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static long GetInt32Element(object? array, long index) => Element(GetArray(array).Ints, index);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static void SetInt32Element(object? array, long index, long value) => Element(GetArray(array).Ints, index) = (int)value;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static long GetInt64Element(object? array, long index) => Element(GetArray(array).Longs, index);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static void SetInt64Element(object? array, long index, long value) => Element(GetArray(array).Longs, index) = value;

    public static object? GetReferenceElement(object? array, long index)
    {
        var elements = GetArray(array).References;
        if ((uint)index >= (uint)elements.Length)
            throw Traps.OutOfBoundsArray();

        return elements[(uint)index];
    }

    public static void SetReferenceElement(object? array, long index, object? value)
    {
        var elements = GetArray(array).References;
        if ((uint)index >= (uint)elements.Length)
            throw Traps.OutOfBoundsArray();

        elements[(uint)index] = value;
    }

    // ------------------------------------------------------------------------------------------------------------
    // Memory
    // ------------------------------------------------------------------------------------------------------------

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static byte* Address(ManagedMemory memory, long address, long offset, int size) => memory.GetAddress(memory.Is64 ? (ulong)address : (uint)address, (ulong)offset, size);

    /// <summary>The address of the first byte of an access of <paramref name="size"/> bytes, when the compiled code does not check it inline.</summary>
    public static nint GetMemoryAddress(ManagedMemory memory, long address, long offset, int size) => (nint)Address(memory, address, offset, size);

    /// <summary>The trap of an access out of a memory (the inline accesses of the compiled code throw it).</summary>
    public static Exception OutOfBoundsMemoryTrap() => Traps.OutOfBoundsMemory();

    public static long MemorySize(ManagedMemory memory) => (long)memory.Size;

    public static long MemoryGrow(ManagedMemory memory, long delta)
    {
        var result = memory.TryGrow(memory.Is64 ? (ulong)delta : (uint)delta);
        return memory.Is64 ? result : (int)result;
    }

    /// <summary>
    /// <c>memory.copy</c>, as the interpreter runs it (see <see cref="Machine"/>): the ranges may overlap. As for
    /// <see cref="BulkMemoryFill"/>, the name is not the one of the operation (see <see cref="Op.MemoryCopy"/>).
    /// </summary>
    /// <returns>Whether the operation is large (see <see cref="Machine.InterruptibleBulkSize"/>).</returns>
    public static bool BulkMemoryCopy(ManagedMemory destinationMemory, ManagedMemory sourceMemory, long destinationValue, long sourceValue, long countValue)
    {
        var destination = destinationMemory.Is64 ? (ulong)destinationValue : (uint)destinationValue;
        var source = sourceMemory.Is64 ? (ulong)sourceValue : (uint)sourceValue;
        var count = destinationMemory.Is64 && sourceMemory.Is64 ? (ulong)countValue : (uint)countValue;
        var sourcePointer = sourceMemory.GetRange(source, count);
        var destinationPointer = destinationMemory.GetRange(destination, count);
        Buffer.MemoryCopy(sourcePointer, destinationPointer, (long)count, (long)count);
        return count > Machine.InterruptibleBulkSize;
    }

    /// <summary>
    /// <c>memory.fill</c>, as the interpreter runs it (see <see cref="Machine"/>). The name is not the one of the operation
    /// (see <see cref="Op.MemoryFill"/>): the compiler would register a method named <c>MemoryFill</c> as a store, whose parameters it has.
    /// </summary>
    /// <returns>Whether the operation is large (see <see cref="Machine.InterruptibleBulkSize"/>).</returns>
    public static bool BulkMemoryFill(ManagedMemory memory, long destinationValue, long value, long countValue)
    {
        var destination = memory.Is64 ? (ulong)destinationValue : (uint)destinationValue;
        var count = memory.Is64 ? (ulong)countValue : (uint)countValue;
        var pointer = memory.GetRange(destination, count);
        new Span<byte>(pointer, (int)count).Fill((byte)value);
        return count > Machine.InterruptibleBulkSize;
    }

    /// <summary>
    /// <c>memory.copy</c> in a memory that is not shared and has 32-bit addresses, whose address and size are in the locals of
    /// the compiled code. Most copies are small: the bytes are all read before the first write, so the ranges may overlap.
    /// </summary>
    /// <returns>Whether the operation is large (see <see cref="Machine.InterruptibleBulkSize"/>).</returns>
    public static bool CopyInMemory(nint memory, ulong length, int destinationValue, int sourceValue, int countValue)
    {
        CopyInMemoryInline(memory, length, destinationValue, sourceValue, countValue);
        return (uint)countValue > Machine.InterruptibleBulkSize;
    }

    /// <summary><see cref="CopyInMemory"/>, for a constant number of bytes: the JIT keeps the code of this number only.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static void CopyInMemoryInline(nint memory, ulong length, int destinationValue, int sourceValue, int countValue)
    {
        var count = (ulong)(uint)countValue;
        if ((uint)sourceValue + count > length || (uint)destinationValue + count > length)
            throw Traps.OutOfBoundsMemory();

        var source = (byte*)memory + (uint)sourceValue;
        var destination = (byte*)memory + (uint)destinationValue;
        if (count > 64)
        {
            Buffer.MemoryCopy(source, destination, count, count);
        }
        else if (count > 32)
        {
            var value0 = Vector128.Load(source);
            var value1 = Vector128.Load(source + 16);
            var value2 = Vector128.Load(source + count - 32);
            var value3 = Vector128.Load(source + count - 16);
            value0.Store(destination);
            value1.Store(destination + 16);
            value2.Store(destination + count - 32);
            value3.Store(destination + count - 16);
        }
        else if (count >= 16)
        {
            var start = Vector128.Load(source);
            var end = Vector128.Load(source + count - 16);
            start.Store(destination);
            end.Store(destination + count - 16);
        }
        else if (count >= 8)
        {
            var start = Unsafe.ReadUnaligned<ulong>(source);
            var end = Unsafe.ReadUnaligned<ulong>(source + count - 8);
            Unsafe.WriteUnaligned(destination, start);
            Unsafe.WriteUnaligned(destination + count - 8, end);
        }
        else if (count >= 4)
        {
            var start = Unsafe.ReadUnaligned<uint>(source);
            var end = Unsafe.ReadUnaligned<uint>(source + count - 4);
            Unsafe.WriteUnaligned(destination, start);
            Unsafe.WriteUnaligned(destination + count - 4, end);
        }
        else if (count > 0)
        {
            var start = source[0];
            var middle = source[count >> 1];
            var end = source[count - 1];
            destination[0] = start;
            destination[count >> 1] = middle;
            destination[count - 1] = end;
        }
    }

    /// <summary><c>memory.fill</c> in a memory that is not shared and has 32-bit addresses (see <see cref="CopyInMemory"/>).</summary>
    /// <returns>Whether the operation is large (see <see cref="Machine.InterruptibleBulkSize"/>).</returns>
    public static bool FillInMemory(nint memory, ulong length, int destinationValue, int value, int countValue)
    {
        FillInMemoryInline(memory, length, destinationValue, value, countValue);
        return (uint)countValue > Machine.InterruptibleBulkSize;
    }

    /// <summary><see cref="FillInMemory"/>, for a constant number of bytes: the JIT keeps the code of this number only.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static void FillInMemoryInline(nint memory, ulong length, int destinationValue, int value, int countValue)
    {
        var count = (ulong)(uint)countValue;
        if ((uint)destinationValue + count > length)
            throw Traps.OutOfBoundsMemory();

        var destination = (byte*)memory + (uint)destinationValue;
        if (count > 64)
        {
            FillBlock(destination, (byte)value, (uint)count);
        }
        else if (count >= 16)
        {
            var bytes = Vector128.Create((byte)value);
            bytes.Store(destination);
            if (count > 32)
            {
                bytes.Store(destination + 16);
                bytes.Store(destination + count - 32);
            }

            bytes.Store(destination + count - 16);
        }
        else if (count >= 4)
        {
            var bytes = (byte)value * 0x0101_0101_0101_0101UL;
            if (count >= 8)
            {
                Unsafe.WriteUnaligned(destination, bytes);
                Unsafe.WriteUnaligned(destination + count - 8, bytes);
            }
            else
            {
                Unsafe.WriteUnaligned(destination, (uint)bytes);
                Unsafe.WriteUnaligned(destination + count - 4, (uint)bytes);
            }
        }
        else if (count > 0)
        {
            destination[0] = (byte)value;
            destination[count >> 1] = (byte)value;
            destination[count - 1] = (byte)value;
        }
    }

    /// <summary>
    /// Not inlined: the JIT of .NET would see a block of a constant size, and use again the values that the code loaded from the
    /// memory before the block was written.
    /// </summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void FillBlock(byte* destination, byte value, uint count) => NativeMemory.Fill(destination, count, value);

    /// <summary>
    /// Returns the number that has the given bits. The value goes through 64 bits: with <see cref="BitConverter.Int32BitsToSingle"/>,
    /// the JIT of .NET loads the 4 bytes at the address of an operand that is a load of 1 or 2 bytes (outside of the memory
    /// for its last bytes).
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static float BitsToSingle(int bits) => Vector128.CreateScalarUnsafe((ulong)(uint)bits).AsSingle().ToScalar();

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static long I32Load(ManagedMemory memory, long address, long offset) => Unsafe.ReadUnaligned<int>(Address(memory, address, offset, 4));

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static long I64Load(ManagedMemory memory, long address, long offset) => Unsafe.ReadUnaligned<long>(Address(memory, address, offset, 8));

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static long F32Load(ManagedMemory memory, long address, long offset) => Unsafe.ReadUnaligned<int>(Address(memory, address, offset, 4));

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static long F64Load(ManagedMemory memory, long address, long offset) => Unsafe.ReadUnaligned<long>(Address(memory, address, offset, 8));

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static long I32Load8S(ManagedMemory memory, long address, long offset) => *(sbyte*)Address(memory, address, offset, 1);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static long I32Load8U(ManagedMemory memory, long address, long offset) => *Address(memory, address, offset, 1);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static long I32Load16S(ManagedMemory memory, long address, long offset) => Unsafe.ReadUnaligned<short>(Address(memory, address, offset, 2));

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static long I32Load16U(ManagedMemory memory, long address, long offset) => Unsafe.ReadUnaligned<ushort>(Address(memory, address, offset, 2));

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static long I64Load8S(ManagedMemory memory, long address, long offset) => *(sbyte*)Address(memory, address, offset, 1);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static long I64Load8U(ManagedMemory memory, long address, long offset) => *Address(memory, address, offset, 1);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static long I64Load16S(ManagedMemory memory, long address, long offset) => Unsafe.ReadUnaligned<short>(Address(memory, address, offset, 2));

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static long I64Load16U(ManagedMemory memory, long address, long offset) => Unsafe.ReadUnaligned<ushort>(Address(memory, address, offset, 2));

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static long I64Load32S(ManagedMemory memory, long address, long offset) => Unsafe.ReadUnaligned<int>(Address(memory, address, offset, 4));

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static long I64Load32U(ManagedMemory memory, long address, long offset) => Unsafe.ReadUnaligned<uint>(Address(memory, address, offset, 4));

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static void I32Store(ManagedMemory memory, long address, long offset, long value) => Unsafe.WriteUnaligned(Address(memory, address, offset, 4), (int)value);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static void I64Store(ManagedMemory memory, long address, long offset, long value) => Unsafe.WriteUnaligned(Address(memory, address, offset, 8), value);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static void F32Store(ManagedMemory memory, long address, long offset, long value) => Unsafe.WriteUnaligned(Address(memory, address, offset, 4), (int)value);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static void F64Store(ManagedMemory memory, long address, long offset, long value) => Unsafe.WriteUnaligned(Address(memory, address, offset, 8), value);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static void I32Store8(ManagedMemory memory, long address, long offset, long value) => *Address(memory, address, offset, 1) = (byte)value;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static void I32Store16(ManagedMemory memory, long address, long offset, long value) => Unsafe.WriteUnaligned(Address(memory, address, offset, 2), (short)value);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static void I64Store8(ManagedMemory memory, long address, long offset, long value) => *Address(memory, address, offset, 1) = (byte)value;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static void I64Store16(ManagedMemory memory, long address, long offset, long value) => Unsafe.WriteUnaligned(Address(memory, address, offset, 2), (short)value);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static void I64Store32(ManagedMemory memory, long address, long offset, long value) => Unsafe.WriteUnaligned(Address(memory, address, offset, 4), (int)value);

    // ------------------------------------------------------------------------------------------------------------
    // Numbers (the same operations as the interpreter)
    // ------------------------------------------------------------------------------------------------------------

    // The divisors 0 and -1 can trap, or overflow in .NET
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static int I32DivS(int a, int b) => (uint)(b + 1) > 1 ? a / b : Numerics.DivS(a, b);

    public static int I32DivU(int a, int b) => (int)Numerics.DivU((uint)a, (uint)b);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static int I32RemS(int a, int b) => (uint)(b + 1) > 1 ? a % b : Numerics.RemS(a, b);

    public static int I32RemU(int a, int b) => (int)Numerics.RemU((uint)a, (uint)b);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static long I64DivS(long a, long b) => (ulong)(b + 1) > 1 ? a / b : Numerics.DivS(a, b);

    public static long I64DivU(long a, long b) => (long)Numerics.DivU((ulong)a, (ulong)b);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static long I64RemS(long a, long b) => (ulong)(b + 1) > 1 ? a % b : Numerics.RemS(a, b);

    public static long I64RemU(long a, long b) => (long)Numerics.RemU((ulong)a, (ulong)b);

    public static long MultiplyHighSigned(long a, long b) => Math.BigMul(a, b, out _);

    public static long MultiplyHighUnsigned(long a, long b) => (long)Math.BigMul((ulong)a, (ulong)b, out _);

    /// <summary>Returns its argument: the JIT of .NET does not see the value of a constant that the compiler passes to it (see <see cref="IlCompiler"/>).</summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    public static long Opaque(long bits) => bits;
}
