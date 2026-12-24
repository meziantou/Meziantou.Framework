using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;

namespace Meziantou.Framework.WasmEngine;

internal sealed class ManagedTable : WasmTable
{
    private readonly ResourceAllotment _allotment;
    private object?[] _elements;
    private ulong _size;

    /// <summary>Creates a table.</summary>
    /// <param name="store">The store.</param>
    /// <param name="allotment">The part of the resources of the store that the table uses.</param>
    /// <param name="info">The type of the table.</param>
    /// <param name="initialValue">The value of the elements.</param>
    /// <exception cref="WasmAllocationException">The table cannot be allocated.</exception>
    public ManagedTable(ManagedStore store, ResourceAllotment allotment, TableInfo info, object? initialValue)
    {
        Store = store;
        _allotment = allotment;
        Info = info;
        if (info.Minimum > (ulong)store.Options.MaxTableElements || info.Minimum > (ulong)Array.MaxLength)
            throw new WasmAllocationException("The table cannot have more than " + store.Options.MaxTableElements + " elements");

        if (!allotment.TryAddTable((long)info.Minimum))
            throw new WasmAllocationException("The tables of the store cannot have more than " + store.Options.MaxTotalTableElements + " elements");

        try
        {
            _elements = new object?[(int)info.Minimum];
        }
        catch (OutOfMemoryException ex)
        {
            allotment.RemoveTableElements((long)info.Minimum);
            throw new WasmAllocationException("The table of " + info.Minimum + " elements cannot be allocated", ex);
        }

        if (initialValue is not null)
        {
            Array.Fill(_elements, initialValue);
        }

        _size = info.Minimum;
        Type = new WasmTableType(info.ElementType.ToPublic(), info.Minimum, info.Maximum, info.Is64) { Native = info.ElementType };
    }

    public ManagedStore Store { get; }

    public TableInfo Info { get; }

    public ValType ElementType => Info.ElementType;

    public override WasmTableType Type { get; }

    public override ulong Size => _size;

    public object?[] Elements => _elements;

    public int Length => (int)Size;

    /// <summary>Grows the table and returns its previous size, or -1 when it cannot grow (table.grow).</summary>
    public long TryGrow(ulong delta, object? value)
    {
        var size = Size;
        var maximum = Math.Min(Info.Maximum ?? ulong.MaxValue, (ulong)Math.Min(Store.Options.MaxTableElements, Array.MaxLength));
        if (delta > maximum - Math.Min(size, maximum))
            return -1;

        if (!_allotment.TryGrowTable((long)delta))
            return -1;

        var newSize = size + delta;
        if (newSize > (ulong)_elements.Length)
        {
            object?[] elements;
            try
            {
                elements = new object?[(int)Math.Max(newSize, Math.Min((ulong)_elements.Length * 2, maximum))];
            }
            catch (OutOfMemoryException)
            {
                _allotment.RemoveTableElements((long)delta);
                return -1;
            }

            Array.Copy(_elements, elements, (int)size);
            _elements = elements;
        }

        if (value is not null)
        {
            Array.Fill(_elements, value, (int)size, (int)delta);
        }

        _size = newSize;
        return (long)size;
    }

    public override WasmValue Get(ulong index)
    {
        Store.ThrowIfDisposed();
        if (index >= Size)
            throw new WasmAllocationException("The index is out of the bounds of the table");

        return WasmValue.FromReference(_elements[(int)index]);
    }

    public override void Set(ulong index, WasmValue value)
    {
        Store.ThrowIfDisposed();
        if (index >= Size)
            throw new WasmAllocationException("The index is out of the bounds of the table");

        _elements[(int)index] = Store.ToSlot(value, ElementType).R;
    }

    public override ulong Grow(ulong delta, WasmValue value)
    {
        Store.ThrowIfDisposed();
        var reference = Store.ToSlot(value, ElementType).R;
        var previous = TryGrow(delta, reference);
        if (previous < 0)
            throw new WasmAllocationException("The table cannot grow");

        return (ulong)previous;
    }
}

internal sealed class ManagedGlobal : WasmGlobal
{
    public ManagedGlobal(ManagedStore store, ValType valueType, bool mutable, Slot value)
    {
        Store = store;
        ValueType = valueType;
        Mutable = mutable;
        Value = value;
        Type = new WasmGlobalType(valueType.ToPublic(), mutable) { Native = valueType };
    }

    public ManagedStore Store { get; }

    public ValType ValueType { get; }

    public bool Mutable { get; }

    public Slot Value;

    public override WasmGlobalType Type { get; }

    public override WasmValue Get()
    {
        Store.ThrowIfDisposed();
        return Value.ToValue(ValueType);
    }

    public override void Set(WasmValue value)
    {
        Store.ThrowIfDisposed();
        if (!Mutable)
            throw new WasmTypeMismatchException("The global is immutable");

        Value = Store.ToSlot(value, ValueType);
    }
}

internal sealed class ManagedTag(ManagedStore store, DefinedType type) : WasmTag
{
    public ManagedStore Store { get; } = store;

    public DefinedType FunctionType { get; } = type;

    public override WasmTagType Type { get; } = new WasmTagType(Array.ConvertAll(type.Parameters, parameter => parameter.ToPublic())) { Native = type };
}

internal sealed class ManagedException(ManagedTag tag, Slot[] payload) : WasmExceptionReference
{
    /// <summary>The size of an exception that has <paramref name="count"/> values: the object, and its array.</summary>
    public static long GetSize(int count) => 32 + (count == 0 ? 0 : 24 + ((long)count * Unsafe.SizeOf<Slot>()));

    public ManagedTag ManagedTag { get; } = tag;

    public Slot[] Payload { get; } = payload;

    public override WasmTag Tag => ManagedTag;

    public override int ArgumentCount => Payload.Length;

    public override WasmValue GetArgument(int index)
    {
        if ((uint)index >= (uint)Payload.Length)
            throw new WasmAllocationException("The index is out of the bounds of the payload");

        return Payload[index].ToValue(ManagedTag.FunctionType.Parameters[index]);
    }
}

/// <summary>
/// The type of a struct or of an array, and its store: an object references both with one field. The type alone does not identify the
/// store, as the instances of several stores share the types of their module. Each instance creates its own objects (see
/// <see cref="ManagedInstance.GetObjectType"/>): compare their <see cref="DefinedType"/>.
/// </summary>
internal sealed class GcObjectType(ManagedStore store, DefinedType type)
{
    public ManagedStore Store { get; } = store;

    public DefinedType DefinedType { get; } = type;
}

/// <summary>
/// A part of the fields of a struct: a number and a reference, which belong to different fields (see <see cref="GcStructLayout"/>).
/// </summary>
internal struct FieldSlot
{
    public long A;

    public object? R;
}

/// <summary>
/// A struct: its numbers and its references are in an array of <see cref="FieldSlot"/>, at the positions that the
/// <see cref="GcStructLayout"/> of its type gives.
/// </summary>
internal sealed class GcStruct(GcObjectType type, FieldSlot[] fields) : WasmGcObject
{
    private readonly GcObjectType _type = type;

    public ManagedStore Store => _type.Store;

    public DefinedType DefinedType => _type.DefinedType;

    public FieldSlot[] Fields { get; } = fields;

    public override bool IsArray => false;

    /// <summary>The size of a struct whose fields are in <paramref name="slots"/> slots: the object, and the array.</summary>
    public static long GetSize(int slots) => 32 + 24 + ((long)slots * Unsafe.SizeOf<FieldSlot>());

    /// <summary>Reads a field (a packed field keeps the bits of the value that was written).</summary>
    public Slot Get(int index)
    {
        var layout = DefinedType.StructLayout.Fields[index];
        ref readonly var field = ref Fields[layout.Position];
        return layout.Code switch
        {
            ValueCode.Ref => new Slot { R = field.R },
            ValueCode.V128 => new Slot { A = field.A, B = Fields[layout.Position + 1].A },
            _ => new Slot { A = field.A },
        };
    }

    public void Set(int index, in Slot value) => Set(Fields, DefinedType.StructLayout.Fields[index], in value);

    /// <summary>Creates the slots of a struct that has the given values.</summary>
    public static FieldSlot[] CreateFields(GcStructLayout layout, ReadOnlySpan<Slot> values)
    {
        var slots = new FieldSlot[layout.SlotCount];
        var fields = layout.Fields;
        for (var i = 0; i < fields.Length; i++)
        {
            Set(slots, fields[i], in values[i]);
        }

        return slots;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void Set(FieldSlot[] slots, GcFieldLayout layout, in Slot value)
    {
        ref var field = ref slots[layout.Position];
        switch (layout.Code)
        {
            case ValueCode.Ref:
                field.R = value.R;
                break;
            case ValueCode.V128:
                field.A = value.A;
                slots[layout.Position + 1].A = value.B;
                break;
            default:
                field.A = value.A;
                break;
        }
    }
}

/// <summary>An array: the elements are stored in an array of their storage type.</summary>
internal sealed class GcArray : WasmGcObject
{
    // An array of bytes, shorts, integers (i32 and f32), longs (i64 and f64, and two for each v128), or references
    private readonly Array _elements;

    private readonly GcObjectType _type;

    public GcArray(GcObjectType type, int length)
    {
        _type = type;
        Length = length;
        Code = type.DefinedType.Element.Type.Code;
        _elements = Code switch
        {
            ValueCode.I8 => new byte[length],
            ValueCode.I16 => new short[length],
            ValueCode.I32 or ValueCode.F32 => new int[length],
            ValueCode.I64 or ValueCode.F64 => new long[length],
            ValueCode.V128 => new long[length * 2L],
            _ => new object?[length],
        };
    }

    /// <summary>The size of an array: the object, and the array of its elements.</summary>
    public static long GetSize(DefinedType type, int length) => 40 + 24 + ((long)length * type.ElementSize);

    public ManagedStore Store => _type.Store;

    public DefinedType DefinedType => _type.DefinedType;

    public byte[] Bytes => (byte[])_elements;

    public short[] Shorts => (short[])_elements;

    public int[] Ints => (int[])_elements;

    public long[] Longs => (long[])_elements;

    public object?[] References => (object?[])_elements;

    public ValueCode Code { get; }

    public int Length { get; }

    public override bool IsArray => true;

    // The constructor creates the array of the code, and both are read-only: the switches on the code do not test the type of the array

    /// <summary>Reads an element: a packed element is zero-extended, or sign-extended when <paramref name="signed"/>.</summary>
    public Slot Get(int index, bool signed = false) => Code switch
    {
        ValueCode.I8 => new Slot { A = signed ? (sbyte)Unsafe.As<byte[]>(_elements)[index] : Unsafe.As<byte[]>(_elements)[index] },
        ValueCode.I16 => new Slot { A = signed ? Unsafe.As<short[]>(_elements)[index] : (ushort)Unsafe.As<short[]>(_elements)[index] },
        ValueCode.I32 or ValueCode.F32 => new Slot { A = Unsafe.As<int[]>(_elements)[index] },
        ValueCode.I64 or ValueCode.F64 => new Slot { A = Unsafe.As<long[]>(_elements)[index] },
        ValueCode.V128 => new Slot { A = Unsafe.As<long[]>(_elements)[index * 2], B = Unsafe.As<long[]>(_elements)[(index * 2) + 1] },
        _ => new Slot { R = Unsafe.As<object?[]>(_elements)[index] },
    };

    public void Set(int index, in Slot value)
    {
        switch (Code)
        {
            case ValueCode.I8:
                Unsafe.As<byte[]>(_elements)[index] = (byte)value.A;
                break;
            case ValueCode.I16:
                Unsafe.As<short[]>(_elements)[index] = (short)value.A;
                break;
            case ValueCode.I32 or ValueCode.F32:
                Unsafe.As<int[]>(_elements)[index] = (int)value.A;
                break;
            case ValueCode.I64 or ValueCode.F64:
                Unsafe.As<long[]>(_elements)[index] = value.A;
                break;
            case ValueCode.V128:
                Unsafe.As<long[]>(_elements)[index * 2] = value.A;
                Unsafe.As<long[]>(_elements)[(index * 2) + 1] = value.B;
                break;
            default:
                Unsafe.As<object?[]>(_elements)[index] = value.R;
                break;
        }
    }

    public void Fill(int offset, int count, in Slot value)
    {
        switch (Code)
        {
            case ValueCode.I8:
                Bytes.AsSpan(offset, count).Fill((byte)value.A);
                break;
            case ValueCode.I16:
                Shorts.AsSpan(offset, count).Fill((short)value.A);
                break;
            case ValueCode.I32 or ValueCode.F32:
                Ints.AsSpan(offset, count).Fill((int)value.A);
                break;
            case ValueCode.I64 or ValueCode.F64:
                Longs.AsSpan(offset, count).Fill(value.A);
                break;
            case ValueCode.V128:
                MemoryMarshal.Cast<long, Vector128<long>>(Longs.AsSpan(offset * 2, count * 2)).Fill(Vector128.Create(value.A, value.B));
                break;
            default:
                References.AsSpan(offset, count).Fill(value.R);
                break;
        }
    }

    /// <summary>Copies references into an array of references.</summary>
    public void CopyFrom(ReadOnlySpan<object?> source, int destinationOffset) => source.CopyTo(References.AsSpan(destinationOffset));

    /// <summary>Copies elements of an array of the same storage type (the ranges may overlap).</summary>
    public void CopyFrom(GcArray source, int sourceOffset, int destinationOffset, int count)
    {
        switch (Code)
        {
            case ValueCode.I8:
                source.Bytes.AsSpan(sourceOffset, count).CopyTo(Bytes.AsSpan(destinationOffset));
                break;
            case ValueCode.I16:
                source.Shorts.AsSpan(sourceOffset, count).CopyTo(Shorts.AsSpan(destinationOffset));
                break;
            case ValueCode.I32 or ValueCode.F32:
                source.Ints.AsSpan(sourceOffset, count).CopyTo(Ints.AsSpan(destinationOffset));
                break;
            case ValueCode.I64 or ValueCode.F64:
                source.Longs.AsSpan(sourceOffset, count).CopyTo(Longs.AsSpan(destinationOffset));
                break;
            case ValueCode.V128:
                source.Longs.AsSpan(sourceOffset * 2, count * 2).CopyTo(Longs.AsSpan(destinationOffset * 2));
                break;
            default:
                source.References.AsSpan(sourceOffset, count).CopyTo(References.AsSpan(destinationOffset));
                break;
        }
    }

    /// <summary>Writes elements from the bytes of a data segment (little-endian).</summary>
    public void InitializeFromBytes(int offset, ReadOnlySpan<byte> bytes, int count)
    {
        var size = DefinedType.Element.Type.StorageSize;
        if (BitConverter.IsLittleEndian || size == 1)
        {
            // The elements are stored as in the segment
            bytes[..(count * size)].CopyTo(Code switch
            {
                ValueCode.I8 => Bytes.AsSpan(offset),
                ValueCode.I16 => MemoryMarshal.AsBytes(Shorts.AsSpan(offset)),
                ValueCode.I32 or ValueCode.F32 => MemoryMarshal.AsBytes(Ints.AsSpan(offset)),
                ValueCode.V128 => MemoryMarshal.AsBytes(Longs.AsSpan(offset * 2)),
                _ => MemoryMarshal.AsBytes(Longs.AsSpan(offset)),
            });
            return;
        }

        for (var i = 0; i < count; i++)
        {
            var chunk = bytes.Slice(i * size, size);
            var slot = size switch
            {
                1 => new Slot { A = chunk[0] },
                2 => new Slot { A = System.Buffers.Binary.BinaryPrimitives.ReadInt16LittleEndian(chunk) },
                4 => new Slot { A = System.Buffers.Binary.BinaryPrimitives.ReadInt32LittleEndian(chunk) },
                8 => new Slot { A = System.Buffers.Binary.BinaryPrimitives.ReadInt64LittleEndian(chunk) },
                _ => new Slot { A = System.Buffers.Binary.BinaryPrimitives.ReadInt64LittleEndian(chunk), B = System.Buffers.Binary.BinaryPrimitives.ReadInt64LittleEndian(chunk[8..]) },
            };
            Set(offset + i, slot);
        }
    }
}

/// <summary>A function of a store: a function of an instance, or a host function.</summary>
internal abstract class ManagedFunction : WasmFunction
{
    /// <summary>
    /// The typed entry of the code of a compiled function (<see cref="CompiledCode.Typed"/>), once the machine called the
    /// function after it was published (see <see cref="Machine"/>), or null: the compiled callers that find the function at
    /// run time (imports, tables, references) call it with <see cref="TypedInstance"/>, without testing the class of the
    /// function.
    /// </summary>
    public Delegate? Typed;

    /// <summary>
    /// The .NET code of a compiled function (<see cref="CompiledCode.Compiled"/>), once the machine called the function, or
    /// null: it ran without errors, so the compiled callers call it without the machine (see <see cref="Machine.JitCall"/>).
    /// </summary>
    public JitFunction? Entry;

    /// <summary>The instance of a compiled function (the argument of <see cref="Typed"/> and of <see cref="Entry"/>), or null.</summary>
    public ManagedInstance? TypedInstance;

    /// <summary>
    /// The typed entry that the compiled functions of the modules that throw exceptions call (see
    /// <see cref="ModuleInfo.ThrowsExceptions"/>): <see cref="Typed"/>, or the one of a function that can return with an
    /// exception (<see cref="Machine._pendingException"/>), which the other modules call with the machine.
    /// </summary>
    public Delegate? TypedWithExceptions;

    private protected ManagedFunction(ManagedStore store, DefinedType type, object? hostState)
    {
        Store = store;
        DefinedType = type;
        HostState = hostState;
    }

    public ManagedStore Store { get; }

    public DefinedType DefinedType { get; }

    public override WasmFunctionType Type => DefinedType.PublicFunctionType;

    public override void Invoke(ReadOnlySpan<WasmValue> arguments, Span<WasmValue> results) => Store.Invoke(this, arguments, results);
}

internal sealed class CodeFunction : ManagedFunction
{
    public CodeFunction(ManagedStore store, DefinedType type, ManagedInstance instance, CompiledCode code)
        : base(store, type, hostState: null)
    {
        Instance = instance;
        Code = code;
        TypedInstance = instance;
    }

    public ManagedInstance Instance { get; }

    public CompiledCode Code { get; }
}

internal sealed class HostFunction(ManagedStore store, DefinedType type, WasmHostCallback? callback, WasmHostCallerCallback? callerCallback, object? state) : ManagedFunction(store, type, state)
{
    /// <summary>The steps of the function, or null when they receive their caller (<see cref="CallerCallback"/>).</summary>
    public WasmHostCallback? Callback { get; } = callback;

    /// <summary>The steps of the function that receive their caller, or null (<see cref="Callback"/>).</summary>
    public WasmHostCallerCallback? CallerCallback { get; } = callerCallback;

    /// <summary>The kinds of the parameters, or null when the type has a vector or a reference (see <see cref="Machine"/>, which converts the numbers without their types).</summary>
    public WasmValueKind[]? ParameterKinds { get; } = type.NumberKinds.Parameters;

    /// <summary>The kinds of the results, or null when the type has a vector or a reference.</summary>
    public WasmValueKind[]? ResultKinds { get; } = type.NumberKinds.Results;
}

internal sealed class ManagedInstance : WasmInstance
{
    private IReadOnlyList<(string Name, WasmExtern Value)>? _exports;

#pragma warning disable IDE0052 // Remove unread private members: the field keeps the allotment alive as long as the instance
    // The part of the resources of the store that the instance uses: it is given back when nothing references the instance
    private readonly ResourceAllotment _allotment;
#pragma warning restore IDE0052

    private readonly ManagedStore _store;

    // The types of the GC objects, by index of the type in the module: they are created with the first object of each type
    private GcObjectType?[] _objectTypes = [];

    public ManagedInstance(ManagedStore store, ManagedModule module, ResourceAllotment allotment)
    {
        _store = store;
        _allotment = allotment;
        Module = module;
        Types = module.Types;
        var info = module.Info;
        Functions = new ManagedFunction[info.Functions.Count];
        Tables = new ManagedTable[info.Tables.Count];
        Memories = new ManagedMemory[info.Memories.Count];
        Globals = new ManagedGlobal[info.Globals.Count];
        Tags = new ManagedTag[info.Tags.Count];
        Elements = new object?[info.Elements.Count][];
        Data = new ReadOnlyMemory<byte>[info.Data.Count];
    }

    /// <summary>The type of the structs or of the arrays that the instance creates with the type <paramref name="index"/> of its module.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public GcObjectType GetObjectType(int index)
    {
        var types = _objectTypes;
        return (uint)index < (uint)types.Length && types[index] is { } type ? type : CreateObjectType(index);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private GcObjectType CreateObjectType(int index)
    {
        if (_objectTypes.Length == 0)
        {
            _objectTypes = new GcObjectType?[Types.Length];
        }

        return _objectTypes[index] = new GcObjectType(_store, Types[index]);
    }

    public ManagedModule Module { get; }

    /// <summary>The types of the module: the instructions refer to them by index.</summary>
    public DefinedType[] Types { get; }

    public ManagedFunction[] Functions { get; }

    public ManagedTable[] Tables { get; }

    public ManagedMemory[] Memories { get; }

    public ManagedGlobal[] Globals { get; }

    public ManagedTag[] Tags { get; }

    /// <summary>The references of the element segments (empty once dropped).</summary>
    public object?[][] Elements { get; }

    /// <summary>The bytes of the data segments (empty once dropped).</summary>
    public ReadOnlyMemory<byte>[] Data { get; }

    /// <summary>The concrete type of an instruction, or null when its heap type is abstract (its index is -1).</summary>
    public DefinedType? GetHeapType(int index) => index < 0 ? null : Types[index];

    /// <summary>The exports of a re-exported import are the imported objects.</summary>
    public override IReadOnlyList<(string Name, WasmExtern Value)> Exports => _exports ??= CreateExports();

    private List<(string Name, WasmExtern Value)> CreateExports()
    {
        var result = new List<(string Name, WasmExtern Value)>(Module.Info.Exports.Count);
        foreach (var export in Module.Info.Exports)
        {
            WasmExtern value = export.Kind switch
            {
                WasmExternKind.Function => Functions[export.Index],
                WasmExternKind.Table => Tables[export.Index],
                WasmExternKind.Memory => Memories[export.Index],
                WasmExternKind.Global => Globals[export.Index],
                _ => Tags[export.Index],
            };
            result.Add((export.Name, value));
        }

        return result;
    }
}

internal sealed class ManagedModule : WasmModule
{
    private IReadOnlyList<WasmImport>? _imports;
    private IReadOnlyList<WasmExport>? _exports;

    public ManagedModule(WasmRuntime runtime, ModuleInfo info, byte[] bytes)
        : base(bytes)
    {
        Runtime = runtime;
        Info = info;
        Types = [.. info.Types];
    }

    public override WasmRuntime Runtime { get; }

    public ModuleInfo Info { get; }

    /// <summary>The types of the module (see <see cref="ModuleInfo.Types"/>).</summary>
    public DefinedType[] Types { get; }

    public bool LoadedFromCodeCache { get; init; }

    public override bool IsLoadedFromCodeCache => LoadedFromCodeCache;

    public override long EstimatedMemorySize => Info.EstimateSize();

    public override byte[] CreateCodeCache() => CodeCache.Serialize(Info, SourceBytes);

    public override IReadOnlyList<WasmImport> Imports => _imports ??= Info.Imports.ConvertAll(import => new WasmImport(import.Module, import.Name, GetExternType(import.Kind, import.Index)));

    public override IReadOnlyList<WasmExport> Exports => _exports ??= Info.Exports.ConvertAll(export => new WasmExport(export.Name, GetExternType(export.Kind, export.Index)));

    private WasmExternType GetExternType(WasmExternKind kind, int index)
    {
        switch (kind)
        {
            case WasmExternKind.Function:
                return Info.Functions[index].PublicFunctionType;
            case WasmExternKind.Table:
                var table = Info.Tables[index];
                return new WasmTableType(table.ElementType.ToPublic(), table.Minimum, table.Maximum, table.Is64) { Native = table.ElementType };
            case WasmExternKind.Memory:
                var memory = Info.Memories[index];
                return new WasmMemoryType(memory.Minimum, memory.Maximum, memory.Is64, memory.Shared);
            case WasmExternKind.Global:
                var global = Info.Globals[index];
                return new WasmGlobalType(global.Type.ToPublic(), global.Mutable) { Native = global.Type };
            default:
                var tag = Info.Tags[index];
                return new WasmTagType(Array.ConvertAll(tag.Parameters, parameter => parameter.ToPublic())) { Native = tag };
        }
    }

    public override bool IsMutableI16ArrayParameter(WasmFunctionType functionType, int parameterIndex)
    {
        if (functionType.Native is not DefinedType type || (uint)parameterIndex >= (uint)type.Parameters.Length)
            return false;

        var parameter = type.Parameters[parameterIndex];
        return parameter is { IsRef: true, Nullable: true } && ReferenceEquals(parameter.Defined, Runtime.Registry.MutableI16Array);
    }
}
