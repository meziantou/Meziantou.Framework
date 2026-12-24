using System.Buffers.Binary;
using System.Numerics;
using System.Runtime.CompilerServices;
using System.Text;
using Meziantou.Framework.WasmEngine.Components.Binary;

namespace Meziantou.Framework.WasmEngine.Components.Runtime;

internal enum LiftLowerDirection
{
    Lift,
    Lower,
}

/// <summary>The context of a conversion between component values and core values (canonical ABI "LiftLowerContext").</summary>
internal sealed class LiftLowerContext(LiftLowerDirection direction, CanonicalOptions options, ComponentInstanceState instance, object? borrowScope = null)
{
    /// <summary>The approximate size of an object (an array, a string, a case) without its elements.</summary>
    private const int ObjectSize = 48;

    /// <summary>
    /// The size of the .NET objects that the values lifted by the call can still use (see <see cref="WasmStoreOptions.MaxComponentValuesSize"/>).
    /// The canonical ABI limits the length of each list and of each string only, so nested lists whose ranges overlap describe
    /// a huge number of values with a few bytes of memory.
    /// </summary>
    private long _remainingLiftedSize = instance.Store.Store.Options.MaxComponentValuesSize;

    /// <summary>The number of values converted between two calls to <see cref="WasmStoreOptions.CheckInterrupt"/>.</summary>
    private const int InterruptionCheckPeriod = 8192;

    private int _valuesBeforeInterruptionCheck = InterruptionCheckPeriod;
    private ComponentTypeLayouts? _layouts;

    public LiftLowerDirection Direction { get; } = direction;

    public CanonicalOptions Options { get; } = options;

    public ComponentInstanceState Instance { get; } = instance;

    /// <summary>The task (when lowering into a callee) or the subtask (when lifting the arguments of a caller) of the borrowed handles.</summary>
    public object? BorrowScope { get; } = borrowScope;

    /// <summary>Whether the pointers are <c>i64</c>.</summary>
    public bool Is64 { get; } = options.Is64;

    /// <summary>The layout of the values of a type (see <see cref="ComponentTypeLayouts"/>).</summary>
    public ComponentTypeLayout GetLayout(ComponentValueType type)
    {
        if (Direction == LiftLowerDirection.Lift || (type.Features & ComponentTypeFeatures.WideBorrow) == ComponentTypeFeatures.None)
            return type.GetLayout(Is64);

        _layouts ??= new ComponentTypeLayouts(Is64, resource => Instance == resource.Implementation);
        return _layouts.Get(type);
    }

    /// <summary>
    /// Counts values that are converted, and lets the host interrupt the conversion: a call can convert millions of values
    /// without running code of the component.
    /// </summary>
    public void CountConvertedValues(int count)
    {
        _valuesBeforeInterruptionCheck -= count;
        if (_valuesBeforeInterruptionCheck <= 0)
        {
            _valuesBeforeInterruptionCheck = InterruptionCheckPeriod;
            Instance.Store.Store.CheckInterrupt();
        }
    }

    public LiftLowerContext ReverseDirection() => new(Direction == LiftLowerDirection.Lift ? LiftLowerDirection.Lower : LiftLowerDirection.Lift, Options, Instance, BorrowScope);

    /// <summary>Counts an object that contains <paramref name="count"/> values, before it is allocated. Traps when the values of the call are too large (see <see cref="WasmStoreOptions.MaxComponentValuesSize"/>).</summary>
    public void CountLiftedValues(ulong count) => CountLiftedObject(count, Unsafe.SizeOf<ComponentValue>());

    /// <summary>Counts an object that contains <paramref name="count"/> elements of <paramref name="elementSize"/> bytes, before it is allocated.</summary>
    public void CountLiftedObject(ulong count, int elementSize)
    {
        // The count is less than 2^32, so the size does not overflow
        _remainingLiftedSize -= ObjectSize + ((long)count * elementSize);
        ComponentTrap.ThrowIf(_remainingLiftedSize < 0, "lifted values are too large");
    }

    /// <summary>Starts a new count: the values lifted before belong to another operation, such as the previous part of the buffer of a stream.</summary>
    public void ResetLiftedSize() => _remainingLiftedSize = Instance.Store.Store.Options.MaxComponentValuesSize;

    public WasmMemory Memory => Options.Memory ?? throw ComponentTrap.Create("canonical option `memory` is required");

    /// <summary>
    /// The bytes of the memory, which can be native memory (see <see cref="WasmMemory.GetEngineSpan"/>): read this property again after a call of
    /// the guest or of the host, and keep the context alive (<see cref="GC.KeepAlive"/>) until the last use of the bytes.
    /// </summary>
    public Span<byte> Bytes => Memory.GetEngineSpan();

    public ulong MemoryLength => (ulong)Memory.GetEngineSpan().Length;

    public int PointerSize => Is64 ? 8 : 4;

    public ulong Reallocate(ulong old, ulong oldLength, ulong alignment, ulong newLength)
    {
        var realloc = Options.Realloc ?? throw ComponentTrap.Create("canonical option `realloc` is required");

        // The arguments and the result are on the stack (the strings and the lists call realloc at each call)
        var buffer = default(ReallocValues);
        Span<WasmValue> values = buffer;
        var arguments = values[..4];
        if (Is64)
        {
            arguments[0] = WasmValue.FromI64((long)old);
            arguments[1] = WasmValue.FromI64((long)oldLength);
            arguments[2] = WasmValue.FromI64((long)alignment);
            arguments[3] = WasmValue.FromI64((long)newLength);
        }
        else
        {
            arguments[0] = WasmValue.FromI32((int)old);
            arguments[1] = WasmValue.FromI32((int)oldLength);
            arguments[2] = WasmValue.FromI32((int)alignment);
            arguments[3] = WasmValue.FromI32((int)newLength);
        }

        // A function of another type (the validation rejects it) gets the results of its type, as WasmFunction.Call does
        var resultCount = realloc.Type.Results.Length;
        var results = resultCount == 1 ? values.Slice(4, 1) : new WasmValue[resultCount];
        Instance.MayLeave = false;
        try
        {
            realloc.Invoke(arguments, results);
        }
        catch (WasmThrowException ex)
        {
            // The caller of the component would catch the exception, and call the component again
            throw ComponentTrap.CreateFromException(ex);
        }
        finally
        {
            Instance.MayLeave = true;
        }

        var pointer = Is64 ? (ulong)results[0].I64 : (uint)results[0].I32;
        ComponentTrap.ThrowIf(pointer != CanonicalAbi.AlignTo(pointer, alignment), "realloc return: result not aligned");
        ComponentTrap.ThrowIf(pointer + newLength > MemoryLength || pointer + newLength < pointer, "realloc return: beyond end of memory");
        return pointer;
    }

    public ulong Allocate(ulong alignment, ulong length) => Reallocate(0, 0, alignment, length);

    [InlineArray(5)]
    private struct ReallocValues
    {
        private WasmValue _element;
    }
}

/// <summary>The conversions of the canonical ABI (https://github.com/WebAssembly/component-model/blob/main/design/mvp/CanonicalABI.md).</summary>
internal static class CanonicalAbi
{
    public const int MaxFlatParams = 16;
    public const int MaxFlatAsyncParams = 4;
    public const int MaxFlatResults = 1;
    private const ulong MaxStringByteLength = (1UL << 28) - 1;
    private const ulong MaxListByteLength = (1UL << 28) - 1;
    private const uint CanonicalFloat32NaN = 0x7fc00000;
    private const ulong CanonicalFloat64NaN = 0x7ff8000000000000;

    private static readonly UTF8Encoding StrictUtf8 = new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);
    private static readonly UnicodeEncoding StrictUtf16 = new(bigEndian: false, byteOrderMark: false, throwOnInvalidBytes: true);

    // ------------------------------------------------------------------------------------------------------------
    // Predicates
    // ------------------------------------------------------------------------------------------------------------

    public static bool IsNoneOrNumber(ComponentValueType? type) => type is null || type.Kind is ComponentValueTypeKind.U8 or ComponentValueTypeKind.U16 or ComponentValueTypeKind.U32 or ComponentValueTypeKind.U64 or ComponentValueTypeKind.S8 or ComponentValueTypeKind.S16 or ComponentValueTypeKind.S32 or ComponentValueTypeKind.S64 or ComponentValueTypeKind.F32 or ComponentValueTypeKind.F64;

    // ------------------------------------------------------------------------------------------------------------
    // Alignment and size
    // ------------------------------------------------------------------------------------------------------------

    public static ulong AlignTo(ulong pointer, ulong alignment) => (pointer + alignment - 1) / alignment * alignment;

    private static bool PassRepNotHandle(LiftLowerContext cx, ComponentHandleType borrow) => cx.Instance == borrow.Resource.Implementation && cx.Direction == LiftLowerDirection.Lower;

    public static ulong Alignment(LiftLowerContext cx, ComponentValueType type) => cx.GetLayout(type).Alignment;

    public static ulong ElemSize(LiftLowerContext cx, ComponentValueType type) => cx.GetLayout(type).Size;

    // ------------------------------------------------------------------------------------------------------------
    // Loading
    // ------------------------------------------------------------------------------------------------------------

    private static ulong LoadInt(LiftLowerContext cx, ulong pointer, int size)
    {
        var bytes = cx.Bytes.Slice((int)pointer, size);
        var value = size switch
        {
            1 => bytes[0],
            2 => BinaryPrimitives.ReadUInt16LittleEndian(bytes),
            4 => BinaryPrimitives.ReadUInt32LittleEndian(bytes),
            _ => BinaryPrimitives.ReadUInt64LittleEndian(bytes),
        };
        GC.KeepAlive(cx);
        return value;
    }

    public static ComponentValue Load(LiftLowerContext cx, ulong pointer, ComponentValueType type)
    {
        var despecialized = type.Despecialized;
        switch (despecialized.Kind)
        {
            case ComponentValueTypeKind.Bool:
                return ComponentValue.FromBool(LoadInt(cx, pointer, 1) != 0);
            case ComponentValueTypeKind.U8:
                return ComponentValue.FromU8((byte)LoadInt(cx, pointer, 1));
            case ComponentValueTypeKind.U16:
                return ComponentValue.FromU16((ushort)LoadInt(cx, pointer, 2));
            case ComponentValueTypeKind.U32:
                return ComponentValue.FromU32((uint)LoadInt(cx, pointer, 4));
            case ComponentValueTypeKind.U64:
                return ComponentValue.FromU64(LoadInt(cx, pointer, 8));
            case ComponentValueTypeKind.S8:
                return ComponentValue.FromS8((sbyte)LoadInt(cx, pointer, 1));
            case ComponentValueTypeKind.S16:
                return ComponentValue.FromS16((short)LoadInt(cx, pointer, 2));
            case ComponentValueTypeKind.S32:
                return ComponentValue.FromS32((int)LoadInt(cx, pointer, 4));
            case ComponentValueTypeKind.S64:
                return ComponentValue.FromS64((long)LoadInt(cx, pointer, 8));
            case ComponentValueTypeKind.F32:
                return DecodeF32((uint)LoadInt(cx, pointer, 4));
            case ComponentValueTypeKind.F64:
                return DecodeF64(LoadInt(cx, pointer, 8));
            case ComponentValueTypeKind.Char:
                return ConvertI32ToChar((uint)LoadInt(cx, pointer, 4));
            case ComponentValueTypeKind.String:
                var size = cx.PointerSize;
                return LoadStringFromRange(cx, LoadInt(cx, pointer, size), LoadInt(cx, pointer + (ulong)size, size));
            case ComponentValueTypeKind.ErrorContext:
                return LiftErrorContext(cx, LoadInt(cx, pointer, 4));
            case ComponentValueTypeKind.List:
                var list = (ComponentListType)despecialized;
                if (list.FixedLength is { } length)
                    return LoadListFromValidRange(cx, pointer, (ulong)length, list.ElementType);

                var pointerSize = cx.PointerSize;
                return LoadListFromRange(cx, LoadInt(cx, pointer, pointerSize), LoadInt(cx, pointer + (ulong)pointerSize, pointerSize), list.ElementType);
            case ComponentValueTypeKind.Record:
                return LoadRecord(cx, pointer, (ComponentRecordType)despecialized);
            case ComponentValueTypeKind.Variant:
                return LoadVariant(cx, pointer, (ComponentVariantType)despecialized, type);
            case ComponentValueTypeKind.Flags:
                var flags = (ComponentFlagsType)despecialized;
                return UnpackFlags(cx, LoadInt(cx, pointer, (int)ElemSize(cx, flags)), flags);
            case ComponentValueTypeKind.Own:
                return LiftOwn(cx, LoadInt(cx, pointer, 4), (ComponentOwnType)despecialized);
            case ComponentValueTypeKind.Borrow:
                return LiftBorrow(cx, LoadInt(cx, pointer, 4), (ComponentBorrowType)despecialized);
            case ComponentValueTypeKind.Stream:
                return ComponentStreams.LiftStream(cx, LoadInt(cx, pointer, 4), (ComponentStreamType)despecialized);
            case ComponentValueTypeKind.Future:
                return ComponentStreams.LiftFuture(cx, LoadInt(cx, pointer, 4), (ComponentFutureType)despecialized);
            default:
                throw new InvalidOperationException("Unexpected type " + type);
        }
    }

    private static ComponentValue DecodeF32(uint bits) => ComponentValue.FromF32(BitConverter.Int32BitsToSingle((int)CanonicalizeF32(bits)));

    private static ComponentValue DecodeF64(ulong bits) => ComponentValue.FromF64(BitConverter.Int64BitsToDouble((long)CanonicalizeF64(bits)));

    private static uint CanonicalizeF32(uint bits) => float.IsNaN(BitConverter.Int32BitsToSingle((int)bits)) ? CanonicalFloat32NaN : bits;

    private static ulong CanonicalizeF64(ulong bits) => double.IsNaN(BitConverter.Int64BitsToDouble((long)bits)) ? CanonicalFloat64NaN : bits;

    private static ComponentValue ConvertI32ToChar(uint value)
    {
        ComponentTrap.ThrowIf(value >= 0x110000, "invalid `char` bit pattern");
        ComponentTrap.ThrowIf(value is >= 0xD800 and <= 0xDFFF, "invalid `char` bit pattern");
        return ComponentValue.FromChar(new Rune((int)value));
    }

    private static ulong Utf16Tag(LiftLowerContext cx) => 1UL << (cx.PointerSize * 8 - 1);

    public static ComponentValue LoadStringFromRange(LiftLowerContext cx, ulong pointer, ulong taggedCodeUnits)
    {
        var tag = Utf16Tag(cx);
        ulong alignment;
        ulong codeUnits;
        ulong codeUnitSize;
        Encoding encoding;
        switch (cx.Options.StringEncoding)
        {
            case ComponentStringEncoding.Utf8:
                alignment = 1;
                codeUnits = taggedCodeUnits;
                codeUnitSize = 1;
                encoding = StrictUtf8;
                break;

            case ComponentStringEncoding.Utf16:
                alignment = 2;
                codeUnits = taggedCodeUnits;
                codeUnitSize = 2;
                encoding = StrictUtf16;
                break;

            default:
                alignment = 2;
                if ((taggedCodeUnits & tag) != 0)
                {
                    codeUnits = taggedCodeUnits ^ tag;
                    codeUnitSize = 2;
                    encoding = StrictUtf16;
                }
                else
                {
                    codeUnits = taggedCodeUnits;
                    codeUnitSize = 1;
                    encoding = Encoding.Latin1;
                }

                break;
        }

        // The number of code units is compared before it is multiplied: with a 64-bit memory, the product can overflow
        ComponentTrap.ThrowIf(codeUnits > MaxStringByteLength / codeUnitSize, "string content out-of-bounds");
        var byteLength = codeUnits * codeUnitSize;
        ComponentTrap.ThrowIf(pointer != AlignTo(pointer, alignment), "unaligned pointer");
        ComponentTrap.ThrowIf(pointer + byteLength > cx.MemoryLength || pointer > cx.MemoryLength, "string pointer/length out of bounds of memory");

        // At most one UTF-16 code unit per byte, or per 2 bytes for UTF-16
        cx.CountLiftedObject(codeUnits, sizeof(char));
        string value;
        try
        {
            value = encoding.GetString(cx.Bytes.Slice((int)pointer, (int)byteLength));
            GC.KeepAlive(cx);
        }
        catch (DecoderFallbackException)
        {
            throw ComponentTrap.Create("invalid string encoding");
        }

        return ComponentValue.FromString(new ComponentString(value, cx.Options.StringEncoding, codeUnits, ReferenceEquals(encoding, StrictUtf16)));
    }

    private static ComponentValue LiftErrorContext(LiftLowerContext cx, ulong index)
    {
        var handle = cx.Instance.Handles.Get((long)index);
        return handle is ErrorContextHandle errorContext ? ComponentValue.FromErrorContext(errorContext.ErrorContext) : throw ComponentTrap.Create("handle is not an error-context");
    }

    public static ComponentValue LoadListFromRange(LiftLowerContext cx, ulong pointer, ulong length, ComponentValueType elementType)
    {
        var layout = cx.GetLayout(elementType);
        var size = layout.Size;
        ComponentTrap.ThrowIf(length > MaxListByteLength || length * size > MaxListByteLength, "list content out-of-bounds");
        ComponentTrap.ThrowIf(pointer != AlignTo(pointer, layout.Alignment), "list pointer is not aligned");
        ComponentTrap.ThrowIf(pointer + length * size > cx.MemoryLength || pointer > cx.MemoryLength, "list pointer/length out of bounds of memory");
        return LoadListFromValidRange(cx, pointer, length, elementType);
    }

    public static ComponentValue LoadListFromValidRange(LiftLowerContext cx, ulong pointer, ulong length, ComponentValueType elementType)
    {
        if (elementType.Kind == ComponentValueTypeKind.U8)
        {
            cx.CountLiftedObject(length, sizeof(byte));
            var bytes = cx.Bytes.Slice((int)pointer, (int)length).ToArray();
            GC.KeepAlive(cx);
            return ComponentValue.FromByteArray(bytes);
        }

        cx.CountLiftedValues(length);
        var size = ElemSize(cx, elementType);
        var values = new ComponentValue[length];
        if (IsNumber(elementType.Kind))
        {
            LoadNumbers(cx.Bytes.Slice((int)pointer, (int)(length * size)), values, elementType.Kind);
            GC.KeepAlive(cx);
            return ComponentValue.FromListArray(values);
        }

        for (ulong i = 0; i < length; i++)
        {
            cx.CountConvertedValues(1);
            values[i] = Load(cx, pointer + i * size, elementType);
        }

        return ComponentValue.FromListArray(values);
    }

    private static bool IsNumber(ComponentValueTypeKind kind) => kind is ComponentValueTypeKind.U8 or ComponentValueTypeKind.S8 or ComponentValueTypeKind.U16 or ComponentValueTypeKind.S16 or ComponentValueTypeKind.U32 or ComponentValueTypeKind.S32 or ComponentValueTypeKind.U64 or ComponentValueTypeKind.S64 or ComponentValueTypeKind.F32 or ComponentValueTypeKind.F64;

    /// <summary>Loads the elements of a list of numbers (see <see cref="IsNumber"/>), as <see cref="Load"/> does for each element.</summary>
    private static void LoadNumbers(ReadOnlySpan<byte> bytes, ComponentValue[] values, ComponentValueTypeKind kind)
    {
        switch (kind)
        {
            case ComponentValueTypeKind.U8:
                for (var i = 0; i < values.Length; i++)
                {
                    values[i] = ComponentValue.FromU8(bytes[i]);
                }

                break;
            case ComponentValueTypeKind.S8:
                for (var i = 0; i < values.Length; i++)
                {
                    values[i] = ComponentValue.FromS8((sbyte)bytes[i]);
                }

                break;
            case ComponentValueTypeKind.U16:
                for (var i = 0; i < values.Length; i++)
                {
                    values[i] = ComponentValue.FromU16(BinaryPrimitives.ReadUInt16LittleEndian(bytes.Slice(i * 2, 2)));
                }

                break;
            case ComponentValueTypeKind.S16:
                for (var i = 0; i < values.Length; i++)
                {
                    values[i] = ComponentValue.FromS16(BinaryPrimitives.ReadInt16LittleEndian(bytes.Slice(i * 2, 2)));
                }

                break;
            case ComponentValueTypeKind.U32:
                for (var i = 0; i < values.Length; i++)
                {
                    values[i] = ComponentValue.FromU32(BinaryPrimitives.ReadUInt32LittleEndian(bytes.Slice(i * 4, 4)));
                }

                break;
            case ComponentValueTypeKind.S32:
                for (var i = 0; i < values.Length; i++)
                {
                    values[i] = ComponentValue.FromS32(BinaryPrimitives.ReadInt32LittleEndian(bytes.Slice(i * 4, 4)));
                }

                break;
            case ComponentValueTypeKind.U64:
                for (var i = 0; i < values.Length; i++)
                {
                    values[i] = ComponentValue.FromU64(BinaryPrimitives.ReadUInt64LittleEndian(bytes.Slice(i * 8, 8)));
                }

                break;
            case ComponentValueTypeKind.S64:
                for (var i = 0; i < values.Length; i++)
                {
                    values[i] = ComponentValue.FromS64(BinaryPrimitives.ReadInt64LittleEndian(bytes.Slice(i * 8, 8)));
                }

                break;
            case ComponentValueTypeKind.F32:
                for (var i = 0; i < values.Length; i++)
                {
                    values[i] = DecodeF32(BinaryPrimitives.ReadUInt32LittleEndian(bytes.Slice(i * 4, 4)));
                }

                break;
            case ComponentValueTypeKind.F64:
                for (var i = 0; i < values.Length; i++)
                {
                    values[i] = DecodeF64(BinaryPrimitives.ReadUInt64LittleEndian(bytes.Slice(i * 8, 8)));
                }

                break;
            default:
                throw new InvalidOperationException("Unexpected type " + kind.ToString());
        }
    }

    private static ComponentValue LoadRecord(LiftLowerContext cx, ulong pointer, ComponentRecordType record)
    {
        cx.CountLiftedValues((ulong)record.Fields.Length);
        cx.CountConvertedValues(record.Fields.Length);
        var offsets = cx.GetLayout(record).FieldOffsets;
        var fields = new ComponentValue[record.Fields.Length];
        for (var i = 0; i < fields.Length; i++)
        {
            fields[i] = Load(cx, pointer + offsets[i], record.Fields[i].Type);
        }

        return ComponentValue.FromRecord(fields);
    }

    private static ComponentValue LoadVariant(LiftLowerContext cx, ulong pointer, ComponentVariantType variant, ComponentValueType originalType)
    {
        var layout = cx.GetLayout(variant);
        var index = LoadInt(cx, pointer, layout.DiscriminantSize);
        CheckDiscriminant(index, variant, originalType);
        cx.CountLiftedValues(1);
        var @case = variant.Cases[(int)index];
        return @case.Type is { } type ? ComponentValue.FromCase(@case.Name, Load(cx, pointer + layout.PayloadOffset, type)) : ComponentValue.FromCase(@case.Name);
    }

    private static void CheckDiscriminant(ulong index, ComponentVariantType variant, ComponentValueType originalType)
    {
        if (index < (ulong)variant.Cases.Length)
            return;

        throw ComponentTrap.Create(originalType.Kind switch
        {
            ComponentValueTypeKind.Option => "invalid option discriminant",
            ComponentValueTypeKind.Result => "invalid result discriminant",
            ComponentValueTypeKind.Enum => "invalid enum discriminant",
            _ => "invalid variant discriminant",
        });
    }

    private static ComponentValue UnpackFlags(LiftLowerContext cx, ulong value, ComponentFlagsType flags)
    {
        cx.CountLiftedObject((ulong)BitOperations.PopCount(value), IntPtr.Size);
        var labels = new List<string>();
        for (var i = 0; i < flags.Labels.Length; i++)
        {
            if ((value & (1UL << i)) != 0)
            {
                labels.Add(flags.Labels[i]);
            }
        }

        return ComponentValue.FromFlags(labels);
    }

    private static ComponentValue LiftOwn(LiftLowerContext cx, ulong index, ComponentOwnType type)
    {
        var item = cx.Instance.Handles.Remove((long)index);
        if (item is not ResourceHandle handle)
            throw ComponentTrap.Create("handle index is not a resource");

        ComponentTrap.ThrowIf(!ReferenceEquals(handle.Type, type.Resource), "handle index used with the wrong type");
        ComponentTrap.ThrowIf(handle.LendCount != 0, "cannot remove owned resource while borrowed");
        ComponentTrap.ThrowIf(!handle.Own, "cannot lift own from a borrow");
        ComponentTrap.ThrowIf(handle.Destroyed, "the resource is dropped");
        cx.Instance.Store.RemoveOwnedResource(handle);
        return ComponentValue.FromResource(handle.Resource);
    }

    private static ComponentValue LiftBorrow(LiftLowerContext cx, ulong index, ComponentBorrowType type)
    {
        var item = cx.Instance.Handles.Get((long)index);
        if (item is not ResourceHandle handle)
            throw ComponentTrap.Create("handle index is not a resource");

        ComponentTrap.ThrowIf(!ReferenceEquals(handle.Type, type.Resource), "handle index used with the wrong type");
        (cx.BorrowScope as Subtask)?.AddLender(handle);
        return ComponentValue.FromResource(handle.Resource);
    }

    // ------------------------------------------------------------------------------------------------------------
    // Storing
    // ------------------------------------------------------------------------------------------------------------

    private static void StoreInt(LiftLowerContext cx, ulong value, ulong pointer, int size)
    {
        var bytes = cx.Bytes.Slice((int)pointer, size);
        switch (size)
        {
            case 1:
                bytes[0] = (byte)value;
                break;
            case 2:
                BinaryPrimitives.WriteUInt16LittleEndian(bytes, (ushort)value);
                break;
            case 4:
                BinaryPrimitives.WriteUInt32LittleEndian(bytes, (uint)value);
                break;
            default:
                BinaryPrimitives.WriteUInt64LittleEndian(bytes, value);
                break;
        }

        GC.KeepAlive(cx);
    }

    private static void Expect(ComponentValue value, ComponentValueKind kind, ComponentValueType type)
    {
        if (value.Kind != kind)
            throw new WasmTypeMismatchException("The value " + value + " is not a " + type);
    }

    public static void Store(LiftLowerContext cx, ComponentValue value, ComponentValueType type, ulong pointer)
    {
        var despecialized = type.Despecialized;
        switch (despecialized.Kind)
        {
            case ComponentValueTypeKind.Bool:
                Expect(value, ComponentValueKind.Bool, type);
                StoreInt(cx, value.Bits, pointer, 1);
                break;
            case ComponentValueTypeKind.U8 or ComponentValueTypeKind.S8:
                ExpectNumber(value, despecialized);
                StoreInt(cx, value.Bits, pointer, 1);
                break;
            case ComponentValueTypeKind.U16 or ComponentValueTypeKind.S16:
                ExpectNumber(value, despecialized);
                StoreInt(cx, value.Bits, pointer, 2);
                break;
            case ComponentValueTypeKind.U32 or ComponentValueTypeKind.S32:
                ExpectNumber(value, despecialized);
                StoreInt(cx, value.Bits, pointer, 4);
                break;
            case ComponentValueTypeKind.U64 or ComponentValueTypeKind.S64:
                ExpectNumber(value, despecialized);
                StoreInt(cx, value.Bits, pointer, 8);
                break;
            case ComponentValueTypeKind.F32:
                Expect(value, ComponentValueKind.F32, type);
                StoreInt(cx, CanonicalizeF32((uint)value.Bits), pointer, 4);
                break;
            case ComponentValueTypeKind.F64:
                Expect(value, ComponentValueKind.F64, type);
                StoreInt(cx, CanonicalizeF64(value.Bits), pointer, 8);
                break;
            case ComponentValueTypeKind.Char:
                Expect(value, ComponentValueKind.Char, type);
                StoreInt(cx, value.Bits, pointer, 4);
                break;
            case ComponentValueTypeKind.String:
                Expect(value, ComponentValueKind.String, type);
                var (begin, taggedCodeUnits) = StoreStringIntoRange(cx, value);
                StoreInt(cx, begin, pointer, cx.PointerSize);
                StoreInt(cx, taggedCodeUnits, pointer + (ulong)cx.PointerSize, cx.PointerSize);
                break;
            case ComponentValueTypeKind.ErrorContext:
                Expect(value, ComponentValueKind.ErrorContext, type);
                StoreInt(cx, (ulong)cx.Instance.AddErrorContext(value.AsErrorContext()), pointer, 4);
                break;
            case ComponentValueTypeKind.List:
                Expect(value, ComponentValueKind.List, type);
                var list = (ComponentListType)despecialized;
                if (list.FixedLength is { } length)
                {
                    if (value.ListLength != length)
                        throw new WasmTypeMismatchException("The list " + value + " does not have " + length.ToString(System.Globalization.CultureInfo.InvariantCulture) + " elements");

                    StoreListIntoValidRange(cx, value, pointer, list.ElementType);
                }
                else
                {
                    var (listPointer, listLength) = StoreListIntoRange(cx, value, list.ElementType);
                    StoreInt(cx, listPointer, pointer, cx.PointerSize);
                    StoreInt(cx, listLength, pointer + (ulong)cx.PointerSize, cx.PointerSize);
                }

                break;
            case ComponentValueTypeKind.Record:
                Expect(value, ComponentValueKind.Record, type);
                var record = (ComponentRecordType)despecialized;
                var fields = value.RecordFields;
                if (fields.Length != record.Fields.Length)
                    throw new WasmTypeMismatchException("The value " + value + " does not have the fields of " + type);

                cx.CountConvertedValues(fields.Length);
                var offsets = cx.GetLayout(record).FieldOffsets;
                for (var i = 0; i < fields.Length; i++)
                {
                    Store(cx, fields[i], record.Fields[i].Type, pointer + offsets[i]);
                }

                break;
            case ComponentValueTypeKind.Variant:
                var variant = (ComponentVariantType)despecialized;
                var (caseIndex, caseValue) = MatchCase(value, variant, type);
                var layout = cx.GetLayout(variant);
                StoreInt(cx, (ulong)caseIndex, pointer, layout.DiscriminantSize);
                if (variant.Cases[caseIndex].Type is { } caseType)
                {
                    Store(cx, caseValue!.Value, caseType, pointer + layout.PayloadOffset);
                }

                break;
            case ComponentValueTypeKind.Flags:
                var flags = (ComponentFlagsType)despecialized;
                StoreInt(cx, PackFlags(value, flags), pointer, (int)ElemSize(cx, flags));
                break;
            case ComponentValueTypeKind.Own:
                StoreInt(cx, (ulong)AddOwn(cx, value, (ComponentOwnType)despecialized), pointer, 4);
                break;
            case ComponentValueTypeKind.Borrow:
                var borrow = (ComponentBorrowType)despecialized;
                if (PassRepNotHandle(cx, borrow))
                {
                    StoreInt(cx, (ulong)GetResource(value, borrow).GuestRepresentation, pointer, borrow.Resource.Is64 ? 8 : 4);
                }
                else
                {
                    StoreInt(cx, (ulong)AddBorrow(cx, value, borrow), pointer, 4);
                }

                break;
            case ComponentValueTypeKind.Stream:
                StoreInt(cx, ComponentStreams.LowerStream(cx, value, (ComponentStreamType)despecialized), pointer, 4);
                break;
            case ComponentValueTypeKind.Future:
                StoreInt(cx, ComponentStreams.LowerFuture(cx, value, (ComponentFutureType)despecialized), pointer, 4);
                break;
            default:
                throw new InvalidOperationException("Unexpected type " + type);
        }
    }

    private static void ExpectNumber(ComponentValue value, ComponentValueType type)
    {
        var expected = type.Kind switch
        {
            ComponentValueTypeKind.U8 => ComponentValueKind.U8,
            ComponentValueTypeKind.S8 => ComponentValueKind.S8,
            ComponentValueTypeKind.U16 => ComponentValueKind.U16,
            ComponentValueTypeKind.S16 => ComponentValueKind.S16,
            ComponentValueTypeKind.U32 => ComponentValueKind.U32,
            ComponentValueTypeKind.S32 => ComponentValueKind.S32,
            ComponentValueTypeKind.U64 => ComponentValueKind.U64,
            _ => ComponentValueKind.S64,
        };

        Expect(value, expected, type);
    }

    private static (int Index, ComponentValue? Payload) MatchCase(ComponentValue value, ComponentVariantType variant, ComponentValueType type)
    {
        Expect(value, ComponentValueKind.Case, type);
        var name = value.CaseName;
        var index = variant.GetCaseIndex(name);
        if (index < 0)
            throw new WasmTypeMismatchException("The case '" + name + "' is not a case of " + type);

        if ((variant.Cases[index].Type is null) != (value.Payload is null))
            throw new WasmTypeMismatchException("The payload of the case '" + name + "' does not match the type " + type);

        return (index, value.Payload);
    }

    private static ulong PackFlags(ComponentValue value, ComponentFlagsType flags)
    {
        Expect(value, ComponentValueKind.Flags, flags);
        ulong result = 0;
        foreach (var label in value.AsFlags())
        {
            var index = flags.Labels.IndexOf(label, 0, StringComparer.Ordinal);
            if (index < 0)
                throw new WasmTypeMismatchException("The label '" + label + "' is not a label of " + flags);

            result |= 1UL << index;
        }

        return result;
    }

    private static ComponentResource GetResource(ComponentValue value, ComponentHandleType type)
    {
        Expect(value, ComponentValueKind.Resource, type);
        var resource = value.AsResource();
        if (!ReferenceEquals(resource.Type, type.Resource))
            throw ComponentTrap.Create("handle index used with the wrong type");

        // The host can keep a resource after its last owned handle is dropped: the representation, usually an address in the
        // memory of the component, is not valid after the destructor
        if (resource.Dropped && !type.Resource.IsHostResource)
            throw ComponentTrap.Create("the resource is dropped");

        return resource;
    }

    private static int AddOwn(LiftLowerContext cx, ComponentValue value, ComponentOwnType type) => cx.Instance.AddOwnedResource(GetResource(value, type));

    private static int AddBorrow(LiftLowerContext cx, ComponentValue value, ComponentBorrowType type)
    {
        var scope = cx.BorrowScope as ComponentTask;
        var handle = new ResourceHandle(GetResource(value, type), own: false, scope);
        if (scope is not null)
        {
            scope.BorrowCount++;
        }

        return cx.Instance.Handles.Add(handle);
    }

    // ------------------------------------------------------------------------------------------------------------
    // Strings
    // ------------------------------------------------------------------------------------------------------------

    private enum SimpleEncoding
    {
        Utf8,
        Utf16,
        Latin1,
    }

    public static (ulong Pointer, ulong TaggedCodeUnits) StoreStringIntoRange(LiftLowerContext cx, ComponentValue value)
    {
        // A string of the host is UTF-16: its code units are its chars
        var (source, sourceEncoding, codeUnits, isUtf16) = value.Object is ComponentString lifted
            ? (lifted.Value, lifted.Encoding, lifted.CodeUnits, lifted.IsUtf16)
            : (value.AsString(), ComponentStringEncoding.Utf16, (ulong)value.AsString().Length, true);

        ValidateScalarValues(source);
        var simpleEncoding = sourceEncoding switch
        {
            ComponentStringEncoding.Utf8 => SimpleEncoding.Utf8,
            ComponentStringEncoding.Utf16 => SimpleEncoding.Utf16,
            _ => isUtf16 ? SimpleEncoding.Utf16 : SimpleEncoding.Latin1,
        };

        switch (cx.Options.StringEncoding)
        {
            case ComponentStringEncoding.Utf8:
                return simpleEncoding switch
                {
                    SimpleEncoding.Utf8 => StoreStringCopy(cx, source, codeUnits, 1, 1, StrictUtf8),
                    SimpleEncoding.Utf16 => StoreStringToUtf8(cx, source, codeUnits, codeUnits * 3),
                    _ => StoreStringToUtf8(cx, source, codeUnits, codeUnits * 2),
                };

            case ComponentStringEncoding.Utf16:
                return simpleEncoding switch
                {
                    SimpleEncoding.Utf8 => StoreUtf8ToUtf16(cx, source, codeUnits),
                    _ => StoreStringCopy(cx, source, codeUnits, 2, 2, StrictUtf16),
                };

            default:
                if (sourceEncoding != ComponentStringEncoding.Latin1Utf16)
                    return StoreStringToLatin1OrUtf16(cx, source, codeUnits);

                return simpleEncoding == SimpleEncoding.Latin1 ? StoreStringCopy(cx, source, codeUnits, 1, 2, Encoding.Latin1) : StoreProbablyUtf16ToLatin1OrUtf16(cx, source, codeUnits);
        }
    }

    private static void ValidateScalarValues(string value)
    {
        if (value.AsSpan().IndexOfAnyInRange('\uD800', '\uDFFF') < 0)
            return;

        for (var i = 0; i < value.Length; i++)
        {
            if (char.IsSurrogate(value[i]))
            {
                if (!char.IsHighSurrogate(value[i]) || i + 1 >= value.Length || !char.IsLowSurrogate(value[i + 1]))
                    throw new WasmTypeMismatchException("The string contains an unpaired surrogate, which is not a Unicode scalar value");

                i++;
            }
        }
    }

    private static void Write(LiftLowerContext cx, ulong pointer, ReadOnlySpan<byte> bytes)
    {
        ComponentTrap.ThrowIf(pointer + (ulong)bytes.Length > cx.MemoryLength, "string pointer/length out of bounds of memory");
        bytes.CopyTo(cx.Bytes[(int)pointer..]);
        GC.KeepAlive(cx);
    }

    private static (ulong, ulong) StoreStringCopy(LiftLowerContext cx, string source, ulong codeUnits, ulong destinationCodeUnitSize, ulong destinationAlignment, Encoding destinationEncoding)
    {
        ComponentTrap.ThrowIf(codeUnits > MaxStringByteLength / destinationCodeUnitSize, "string content out-of-bounds");
        var byteLength = destinationCodeUnitSize * codeUnits;
        var pointer = cx.Allocate(destinationAlignment, byteLength);
        WriteEncoded(cx, pointer, byteLength, destinationEncoding, source, start: 0, encodedStart: 0);
        return (pointer, codeUnits);
    }

    private static (ulong, ulong) StoreStringToUtf8(LiftLowerContext cx, string source, ulong codeUnits, ulong worstCaseSize)
    {
        ComponentTrap.ThrowIf(codeUnits > MaxStringByteLength, "string content out-of-bounds");
        var pointer = cx.Allocate(1, codeUnits);

        // The ASCII prefix is written before the reallocation, as one UTF-8 byte per char
        var asciiLength = source.AsSpan().IndexOfAnyExceptInRange('\0', '\u007F');
        if (asciiLength < 0)
        {
            asciiLength = source.Length;
        }

        WriteNarrow(cx, pointer, source.AsSpan(0, asciiLength));
        if (asciiLength == source.Length)
            return (pointer, codeUnits);

        ComponentTrap.ThrowIf(worstCaseSize > MaxStringByteLength * 3, "string content out-of-bounds");
        pointer = cx.Reallocate(pointer, codeUnits, 1, worstCaseSize);
        var encodedLength = (ulong)WriteEncoded(cx, pointer, worstCaseSize, StrictUtf8, source, start: asciiLength, encodedStart: asciiLength);
        if (worstCaseSize > encodedLength)
        {
            pointer = cx.Reallocate(pointer, worstCaseSize, 1, encodedLength);
        }

        return (pointer, encodedLength);
    }

    /// <summary>Writes chars that are all lower than 0x100 as one byte each (ASCII and Latin-1).</summary>
    private static void WriteNarrow(LiftLowerContext cx, ulong pointer, ReadOnlySpan<char> chars)
    {
        ComponentTrap.ThrowIf(pointer + (ulong)chars.Length > cx.MemoryLength, "string pointer/length out of bounds of memory");
        Encoding.Latin1.GetBytes(chars, cx.Bytes.Slice((int)pointer, chars.Length));
        GC.KeepAlive(cx);
    }

    /// <summary>
    /// Writes the chars of <paramref name="source"/> from <paramref name="start"/>, encoded, at <paramref name="encodedStart"/> in the
    /// range of <paramref name="rangeLength"/> bytes at <paramref name="pointer"/> (a range that realloc returned, so in the memory),
    /// and returns the encoded length of the whole string. The range already contains the encoded chars before <paramref name="start"/>.
    /// </summary>
    private static int WriteEncoded(LiftLowerContext cx, ulong pointer, ulong rangeLength, Encoding encoding, string source, int start, int encodedStart)
    {
        // The range is large enough for the encoded string: the chars are encoded in place, without an intermediate array
        if ((ulong)encodedStart <= rangeLength && encoding.TryGetBytes(source.AsSpan(start), cx.Bytes.Slice((int)pointer + encodedStart, (int)(rangeLength - (ulong)encodedStart)), out var written))
            return encodedStart + written;

        var encoded = encoding.GetBytes(source);
        Write(cx, pointer + (ulong)encodedStart, encoded.AsSpan(encodedStart));
        return encoded.Length;
    }

    private static (ulong, ulong) StoreUtf8ToUtf16(LiftLowerContext cx, string source, ulong codeUnits)
    {
        ComponentTrap.ThrowIf(codeUnits > MaxStringByteLength, "string content out-of-bounds");
        var worstCaseSize = 2 * codeUnits;
        var pointer = cx.Allocate(2, worstCaseSize);
        var encoded = StrictUtf16.GetBytes(source);
        Write(cx, pointer, encoded);
        if ((ulong)encoded.Length < worstCaseSize)
        {
            pointer = cx.Reallocate(pointer, worstCaseSize, 2, (ulong)encoded.Length);
        }

        return (pointer, (ulong)encoded.Length / 2);
    }

    private static (ulong, ulong) StoreStringToLatin1OrUtf16(LiftLowerContext cx, string source, ulong codeUnits)
    {
        ComponentTrap.ThrowIf(codeUnits > MaxStringByteLength, "string content out-of-bounds");
        var pointer = cx.Allocate(2, codeUnits);

        // The Latin-1 prefix is written before the reallocation, as one byte per char (a char lower than 0x100 is a rune)
        var latin1PrefixLength = source.AsSpan().IndexOfAnyExceptInRange('\0', 'ÿ');
        if (latin1PrefixLength < 0)
        {
            latin1PrefixLength = source.Length;
        }

        WriteNarrow(cx, pointer, source.AsSpan(0, latin1PrefixLength));
        var latin1Length = (ulong)latin1PrefixLength;
        if (latin1PrefixLength < source.Length)
        {
            var worstCaseSize = 2 * codeUnits;
            pointer = cx.Reallocate(pointer, codeUnits, 2, worstCaseSize);
            var bytes = cx.Bytes;
            for (var j = (long)latin1Length - 1; j >= 0; j--)
            {
                bytes[(int)pointer + (2 * (int)j)] = bytes[(int)pointer + (int)j];
                bytes[(int)pointer + (2 * (int)j) + 1] = 0;
            }

            var encodedLength = (ulong)WriteEncoded(cx, pointer, worstCaseSize, StrictUtf16, source, start: latin1PrefixLength, encodedStart: 2 * latin1PrefixLength);
            if (worstCaseSize > encodedLength)
            {
                pointer = cx.Reallocate(pointer, worstCaseSize, 2, encodedLength);
            }

            return (pointer, (encodedLength / 2) | Utf16Tag(cx));
        }

        if (latin1Length < codeUnits)
        {
            pointer = cx.Reallocate(pointer, codeUnits, 2, latin1Length);
        }

        return (pointer, latin1Length);
    }

    private static (ulong, ulong) StoreProbablyUtf16ToLatin1OrUtf16(LiftLowerContext cx, string source, ulong codeUnits)
    {
        ComponentTrap.ThrowIf(codeUnits > MaxStringByteLength, "string content out-of-bounds");
        var sourceByteLength = 2 * codeUnits;
        var pointer = cx.Allocate(2, sourceByteLength);
        var encoded = StrictUtf16.GetBytes(source);
        Write(cx, pointer, encoded);
        if (source.AsSpan().ContainsAnyExceptInRange('\0', 'ÿ'))
            return (pointer, ((ulong)encoded.Length / 2) | Utf16Tag(cx));

        var latin1Size = (ulong)encoded.Length / 2;
        var bytes = cx.Bytes;
        for (var i = 0; i < (int)latin1Size; i++)
        {
            bytes[(int)pointer + i] = bytes[(int)pointer + (2 * i)];
        }

        pointer = cx.Reallocate(pointer, sourceByteLength, 2, latin1Size);
        return (pointer, latin1Size);
    }

    // ------------------------------------------------------------------------------------------------------------
    // Lists
    // ------------------------------------------------------------------------------------------------------------

    public static (ulong Pointer, ulong Length) StoreListIntoRange(LiftLowerContext cx, ComponentValue value, ComponentValueType elementType)
    {
        var length = (ulong)value.ListLength;
        var layout = cx.GetLayout(elementType);
        var byteLength = length * layout.Size;
        ComponentTrap.ThrowIf(byteLength > MaxListByteLength, "list content out-of-bounds");
        var pointer = cx.Allocate(layout.Alignment, byteLength);
        StoreListIntoValidRange(cx, value, pointer, elementType);
        return (pointer, length);
    }

    public static void StoreListIntoValidRange(LiftLowerContext cx, ComponentValue value, ulong pointer, ComponentValueType elementType)
    {
        var length = value.ListLength;
        if (elementType.Kind == ComponentValueTypeKind.U8 && value.ByteArray is { } bytes)
        {
            ComponentTrap.ThrowIf(pointer + (ulong)bytes.Length > cx.MemoryLength, "list pointer/length out of bounds of memory");
            bytes.CopyTo(cx.Bytes[(int)pointer..]);
            GC.KeepAlive(cx);
            return;
        }

        var size = ElemSize(cx, elementType);
        if (IsNumber(elementType.Kind) && value.Object is ComponentValue[] values)
        {
            StoreNumbers(cx, values, pointer, elementType, (int)size);
            return;
        }

        for (var i = 0; i < length; i++)
        {
            cx.CountConvertedValues(1);
            Store(cx, value.GetListElement(i), elementType, pointer + ((ulong)i * size));
        }
    }

    /// <summary>Stores the elements of a list of numbers (see <see cref="IsNumber"/>), as <see cref="Store"/> does for each element.</summary>
    private static void StoreNumbers(LiftLowerContext cx, ComponentValue[] values, ulong pointer, ComponentValueType elementType, int size)
    {
        var expectedKind = elementType.Kind switch
        {
            ComponentValueTypeKind.U8 => ComponentValueKind.U8,
            ComponentValueTypeKind.S8 => ComponentValueKind.S8,
            ComponentValueTypeKind.U16 => ComponentValueKind.U16,
            ComponentValueTypeKind.S16 => ComponentValueKind.S16,
            ComponentValueTypeKind.U32 => ComponentValueKind.U32,
            ComponentValueTypeKind.S32 => ComponentValueKind.S32,
            ComponentValueTypeKind.U64 => ComponentValueKind.U64,
            ComponentValueTypeKind.S64 => ComponentValueKind.S64,
            ComponentValueTypeKind.F32 => ComponentValueKind.F32,
            _ => ComponentValueKind.F64,
        };

        // The elements before the first one of another kind are stored, then Store throws for that element
        var count = 0;
        while (count < values.Length && values[count].Kind == expectedKind)
        {
            count++;
        }

        var bytes = cx.Bytes.Slice((int)pointer, count * size);
        switch (elementType.Kind)
        {
            case ComponentValueTypeKind.U8 or ComponentValueTypeKind.S8:
                for (var i = 0; i < count; i++)
                {
                    bytes[i] = (byte)values[i].Bits;
                }

                break;
            case ComponentValueTypeKind.U16 or ComponentValueTypeKind.S16:
                for (var i = 0; i < count; i++)
                {
                    BinaryPrimitives.WriteUInt16LittleEndian(bytes.Slice(i * 2, 2), (ushort)values[i].Bits);
                }

                break;
            case ComponentValueTypeKind.U32 or ComponentValueTypeKind.S32:
                for (var i = 0; i < count; i++)
                {
                    BinaryPrimitives.WriteUInt32LittleEndian(bytes.Slice(i * 4, 4), (uint)values[i].Bits);
                }

                break;
            case ComponentValueTypeKind.U64 or ComponentValueTypeKind.S64:
                for (var i = 0; i < count; i++)
                {
                    BinaryPrimitives.WriteUInt64LittleEndian(bytes.Slice(i * 8, 8), values[i].Bits);
                }

                break;
            case ComponentValueTypeKind.F32:
                for (var i = 0; i < count; i++)
                {
                    BinaryPrimitives.WriteUInt32LittleEndian(bytes.Slice(i * 4, 4), CanonicalizeF32((uint)values[i].Bits));
                }

                break;
            case ComponentValueTypeKind.F64:
                for (var i = 0; i < count; i++)
                {
                    BinaryPrimitives.WriteUInt64LittleEndian(bytes.Slice(i * 8, 8), CanonicalizeF64(values[i].Bits));
                }

                break;
            default:
                throw new InvalidOperationException("Unexpected type " + elementType);
        }

        GC.KeepAlive(cx);
        if (count < values.Length)
        {
            Store(cx, values[count], elementType, pointer + ((ulong)count * (ulong)size));
        }
    }

    // ------------------------------------------------------------------------------------------------------------
    // Flattening
    // ------------------------------------------------------------------------------------------------------------

    public static (CoreValKind[] Parameters, CoreValKind[] Results) FlattenFunctionType(LiftLowerContext cx, ComponentFunctionType type)
    {
        var pointerType = cx.Is64 ? CoreValKind.I64 : CoreValKind.I32;
        var parameters = FlattenTypes(cx.ReverseDirection(), type.ParameterTypes);
        var results = FlattenTypes(cx, type.ResultTypes);
        if (!cx.Options.Async)
        {
            if (parameters.Count > MaxFlatParams)
            {
                parameters = [pointerType];
            }

            if (results.Count > MaxFlatResults)
            {
                if (cx.Direction == LiftLowerDirection.Lift)
                {
                    results = [pointerType];
                }
                else
                {
                    parameters.Add(pointerType);
                    results = [];
                }
            }

            return ([.. parameters], [.. results]);
        }

        if (cx.Direction == LiftLowerDirection.Lift)
        {
            if (parameters.Count > MaxFlatParams)
            {
                parameters = [pointerType];
            }

            return ([.. parameters], cx.Options.Callback is not null ? [CoreValKind.I32] : []);
        }

        if (parameters.Count > MaxFlatAsyncParams)
        {
            parameters = [pointerType];
        }

        if (results.Count > 0)
        {
            parameters.Add(pointerType);
        }

        return ([.. parameters], [CoreValKind.I32]);
    }

    /// <summary>
    /// Flattens types (canonical ABI "flatten_types"). When there are more than <see cref="MaxFlatParams"/> core values, the
    /// list has more than <see cref="MaxFlatParams"/> items but not all the core values: the values are in the memory.
    /// </summary>
    public static List<CoreValKind> FlattenTypes(LiftLowerContext cx, IEnumerable<ComponentValueType> types)
    {
        var result = new List<CoreValKind>();
        foreach (var type in types)
        {
            AddFlatTypes(cx.GetLayout(type), result);
            if (result.Count > MaxFlatParams)
                break;
        }

        return result;
    }

    /// <summary>Adds the core values of a type, or <see cref="ComponentTypeLayout.TooManyFlatValues"/> items when they are too many.</summary>
    public static void AddFlatTypes(ComponentTypeLayout layout, List<CoreValKind> result)
    {
        if (layout.FlatCount == ComponentTypeLayout.TooManyFlatValues)
        {
            result.AddRange(Enumerable.Repeat(CoreValKind.I32, ComponentTypeLayout.TooManyFlatValues));
        }
        else
        {
            result.AddRange(layout.FlatTypes);
        }
    }

    // ------------------------------------------------------------------------------------------------------------
    // Flat lifting
    // ------------------------------------------------------------------------------------------------------------

    /// <summary>An iterator of core values (canonical ABI "CoreValueIter").</summary>
    public sealed class CoreValueIterator(IReadOnlyList<WasmValue> values)
    {
        private int _index;

        public WasmValue Next() => values[_index++];

        public void Skip(int count) => _index += count;

        public ulong NextPointer(LiftLowerContext cx)
        {
            var value = Next();
            return cx.Is64 ? (ulong)value.I64 : (uint)value.I32;
        }
    }

    public static ComponentValue LiftFlat(LiftLowerContext cx, CoreValueIterator values, ComponentValueType type)
    {
        var despecialized = type.Despecialized;
        switch (despecialized.Kind)
        {
            case ComponentValueTypeKind.Bool:
                return ComponentValue.FromBool(values.Next().I32 != 0);
            case ComponentValueTypeKind.U8:
                return ComponentValue.FromU8((byte)values.Next().I32);
            case ComponentValueTypeKind.U16:
                return ComponentValue.FromU16((ushort)values.Next().I32);
            case ComponentValueTypeKind.U32:
                return ComponentValue.FromU32((uint)values.Next().I32);
            case ComponentValueTypeKind.U64:
                return ComponentValue.FromU64((ulong)values.Next().I64);
            case ComponentValueTypeKind.S8:
                return ComponentValue.FromS8((sbyte)values.Next().I32);
            case ComponentValueTypeKind.S16:
                return ComponentValue.FromS16((short)values.Next().I32);
            case ComponentValueTypeKind.S32:
                return ComponentValue.FromS32(values.Next().I32);
            case ComponentValueTypeKind.S64:
                return ComponentValue.FromS64(values.Next().I64);
            case ComponentValueTypeKind.F32:
                return DecodeF32((uint)values.Next().F32Bits);
            case ComponentValueTypeKind.F64:
                return DecodeF64((ulong)values.Next().F64Bits);
            case ComponentValueTypeKind.Char:
                return ConvertI32ToChar((uint)values.Next().I32);
            case ComponentValueTypeKind.String:
                var pointer = values.NextPointer(cx);
                return LoadStringFromRange(cx, pointer, values.NextPointer(cx));
            case ComponentValueTypeKind.ErrorContext:
                return LiftErrorContext(cx, (uint)values.Next().I32);
            case ComponentValueTypeKind.List:
                var list = (ComponentListType)despecialized;
                if (list.FixedLength is { } length)
                {
                    // At most MaxFlatParams elements: the longer lists are in the memory
                    cx.CountLiftedValues((ulong)length);
                    var elements = new ComponentValue[length];
                    for (var i = 0; i < length; i++)
                    {
                        elements[i] = LiftFlat(cx, values, list.ElementType);
                    }

                    return ComponentValue.FromListArray(elements);
                }

                var listPointer = values.NextPointer(cx);
                return LoadListFromRange(cx, listPointer, values.NextPointer(cx), list.ElementType);
            case ComponentValueTypeKind.Record:
                var record = (ComponentRecordType)despecialized;
                cx.CountLiftedValues((ulong)record.Fields.Length);
                var fields = new ComponentValue[record.Fields.Length];
                for (var i = 0; i < fields.Length; i++)
                {
                    fields[i] = LiftFlat(cx, values, record.Fields[i].Type);
                }

                return ComponentValue.FromRecord(fields);
            case ComponentValueTypeKind.Variant:
                return LiftFlatVariant(cx, values, (ComponentVariantType)despecialized, type);
            case ComponentValueTypeKind.Flags:
                return UnpackFlags(cx, (uint)values.Next().I32, (ComponentFlagsType)despecialized);
            case ComponentValueTypeKind.Own:
                return LiftOwn(cx, (uint)values.Next().I32, (ComponentOwnType)despecialized);
            case ComponentValueTypeKind.Borrow:
                return LiftBorrow(cx, (uint)values.Next().I32, (ComponentBorrowType)despecialized);
            case ComponentValueTypeKind.Stream:
                return ComponentStreams.LiftStream(cx, (uint)values.Next().I32, (ComponentStreamType)despecialized);
            case ComponentValueTypeKind.Future:
                return ComponentStreams.LiftFuture(cx, (uint)values.Next().I32, (ComponentFutureType)despecialized);
            default:
                throw new InvalidOperationException("Unexpected type " + type);
        }
    }

    private static ComponentValue LiftFlatVariant(LiftLowerContext cx, CoreValueIterator values, ComponentVariantType variant, ComponentValueType originalType)
    {
        // The first core value is the discriminant
        var flatTypes = cx.GetLayout(variant).FlatTypes.AsSpan(1);
        var caseIndex = (uint)values.Next().I32;
        CheckDiscriminant(caseIndex, variant, originalType);
        cx.CountLiftedValues(1);
        var @case = variant.Cases[(int)caseIndex];
        if (@case.Type is not { } caseType)
        {
            values.Skip(flatTypes.Length);
            return ComponentValue.FromCase(@case.Name);
        }

        var caseFlat = cx.GetLayout(caseType).FlatTypes;
        ComponentValue payload;
        if (flatTypes.StartsWith(caseFlat))
        {
            payload = LiftFlat(cx, values, caseType);
        }
        else
        {
            var coerced = new WasmValue[caseFlat.Length];
            for (var i = 0; i < coerced.Length; i++)
            {
                var value = values.Next();
                coerced[i] = (flatTypes[i], caseFlat[i]) switch
                {
                    (CoreValKind.I32, CoreValKind.F32) => WasmValue.FromF32Bits(value.I32),
                    (CoreValKind.I64, CoreValKind.I32) => WasmValue.FromI32((int)value.I64),
                    (CoreValKind.I64, CoreValKind.F32) => WasmValue.FromF32Bits((int)value.I64),
                    (CoreValKind.I64, CoreValKind.F64) => WasmValue.FromF64Bits(value.I64),
                    _ => value,
                };
            }

            payload = LiftFlat(cx, new CoreValueIterator(coerced), caseType);
        }

        values.Skip(flatTypes.Length - caseFlat.Length);
        return ComponentValue.FromCase(@case.Name, payload);
    }

    // ------------------------------------------------------------------------------------------------------------
    // Flat lowering
    // ------------------------------------------------------------------------------------------------------------

    public static void LowerFlat(LiftLowerContext cx, ComponentValue value, ComponentValueType type, List<WasmValue> result)
    {
        var despecialized = type.Despecialized;
        switch (despecialized.Kind)
        {
            case ComponentValueTypeKind.Bool:
                Expect(value, ComponentValueKind.Bool, type);
                result.Add(WasmValue.FromI32((int)value.Bits));
                break;
            case ComponentValueTypeKind.U8 or ComponentValueTypeKind.U16 or ComponentValueTypeKind.U32 or ComponentValueTypeKind.S8 or ComponentValueTypeKind.S16 or ComponentValueTypeKind.S32:
                ExpectNumber(value, despecialized);
                result.Add(WasmValue.FromI32((int)value.Bits));
                break;
            case ComponentValueTypeKind.U64 or ComponentValueTypeKind.S64:
                ExpectNumber(value, despecialized);
                result.Add(WasmValue.FromI64((long)value.Bits));
                break;
            case ComponentValueTypeKind.F32:
                Expect(value, ComponentValueKind.F32, type);
                result.Add(WasmValue.FromF32Bits((int)CanonicalizeF32((uint)value.Bits)));
                break;
            case ComponentValueTypeKind.F64:
                Expect(value, ComponentValueKind.F64, type);
                result.Add(WasmValue.FromF64Bits((long)CanonicalizeF64(value.Bits)));
                break;
            case ComponentValueTypeKind.Char:
                Expect(value, ComponentValueKind.Char, type);
                result.Add(WasmValue.FromI32((int)value.Bits));
                break;
            case ComponentValueTypeKind.String:
                Expect(value, ComponentValueKind.String, type);
                var (pointer, length) = StoreStringIntoRange(cx, value);
                AddPointer(cx, result, pointer);
                AddPointer(cx, result, length);
                break;
            case ComponentValueTypeKind.ErrorContext:
                Expect(value, ComponentValueKind.ErrorContext, type);
                result.Add(WasmValue.FromI32(cx.Instance.AddErrorContext(value.AsErrorContext())));
                break;
            case ComponentValueTypeKind.List:
                Expect(value, ComponentValueKind.List, type);
                var list = (ComponentListType)despecialized;
                if (list.FixedLength is { } fixedLength)
                {
                    if (value.ListLength != fixedLength)
                        throw new WasmTypeMismatchException("The list " + value + " does not have " + fixedLength.ToString(System.Globalization.CultureInfo.InvariantCulture) + " elements");

                    for (var i = 0; i < fixedLength; i++)
                    {
                        LowerFlat(cx, value.GetListElement(i), list.ElementType, result);
                    }
                }
                else
                {
                    var (listPointer, listLength) = StoreListIntoRange(cx, value, list.ElementType);
                    AddPointer(cx, result, listPointer);
                    AddPointer(cx, result, listLength);
                }

                break;
            case ComponentValueTypeKind.Record:
                Expect(value, ComponentValueKind.Record, type);
                var record = (ComponentRecordType)despecialized;
                var fields = value.RecordFields;
                if (fields.Length != record.Fields.Length)
                    throw new WasmTypeMismatchException("The value " + value + " does not have the fields of " + type);

                for (var i = 0; i < fields.Length; i++)
                {
                    LowerFlat(cx, fields[i], record.Fields[i].Type, result);
                }

                break;
            case ComponentValueTypeKind.Variant:
                LowerFlatVariant(cx, value, (ComponentVariantType)despecialized, type, result);
                break;
            case ComponentValueTypeKind.Flags:
                result.Add(WasmValue.FromI32((int)PackFlags(value, (ComponentFlagsType)despecialized)));
                break;
            case ComponentValueTypeKind.Own:
                result.Add(WasmValue.FromI32(AddOwn(cx, value, (ComponentOwnType)despecialized)));
                break;
            case ComponentValueTypeKind.Borrow:
                var borrow = (ComponentBorrowType)despecialized;
                if (PassRepNotHandle(cx, borrow))
                {
                    var representation = GetResource(value, borrow).GuestRepresentation;
                    result.Add(borrow.Resource.Is64 ? WasmValue.FromI64(representation) : WasmValue.FromI32((int)representation));
                }
                else
                {
                    result.Add(WasmValue.FromI32(AddBorrow(cx, value, borrow)));
                }

                break;
            case ComponentValueTypeKind.Stream:
                result.Add(WasmValue.FromI32((int)ComponentStreams.LowerStream(cx, value, (ComponentStreamType)despecialized)));
                break;
            case ComponentValueTypeKind.Future:
                result.Add(WasmValue.FromI32((int)ComponentStreams.LowerFuture(cx, value, (ComponentFutureType)despecialized)));
                break;
            default:
                throw new InvalidOperationException("Unexpected type " + type);
        }
    }

    private static void AddPointer(LiftLowerContext cx, List<WasmValue> result, ulong value) => result.Add(cx.Is64 ? WasmValue.FromI64((long)value) : WasmValue.FromI32((int)value));

    private static void LowerFlatVariant(LiftLowerContext cx, ComponentValue value, ComponentVariantType variant, ComponentValueType type, List<WasmValue> result)
    {
        var (caseIndex, caseValue) = MatchCase(value, variant, type);

        // The first core value is the discriminant
        var flatTypes = cx.GetLayout(variant).FlatTypes.AsSpan(1);
        result.Add(WasmValue.FromI32(caseIndex));
        var written = 0;
        if (variant.Cases[caseIndex].Type is { } caseType)
        {
            var start = result.Count;
            LowerFlat(cx, caseValue!.Value, caseType, result);
            var caseFlat = cx.GetLayout(caseType).FlatTypes;
            written = caseFlat.Length;
            for (var i = 0; i < caseFlat.Length; i++)
            {
                if (caseFlat[i] == flatTypes[i])
                    continue;

                var item = result[start + i];
                result[start + i] = (caseFlat[i], flatTypes[i]) switch
                {
                    (CoreValKind.F32, CoreValKind.I32) => WasmValue.FromI32(item.F32Bits),
                    (CoreValKind.I32, CoreValKind.I64) => WasmValue.FromI64((uint)item.I32),
                    (CoreValKind.F32, CoreValKind.I64) => WasmValue.FromI64((uint)item.F32Bits),
                    (CoreValKind.F64, CoreValKind.I64) => WasmValue.FromI64(item.F64Bits),
                    _ => item,
                };
            }
        }

        for (var i = written; i < flatTypes.Length; i++)
        {
            result.Add(flatTypes[i] switch
            {
                CoreValKind.I64 => WasmValue.FromI64(0),
                CoreValKind.F32 => WasmValue.FromF32(0),
                CoreValKind.F64 => WasmValue.FromF64(0),
                _ => WasmValue.FromI32(0),
            });
        }
    }

    // ------------------------------------------------------------------------------------------------------------
    // Values
    // ------------------------------------------------------------------------------------------------------------

    /// <summary>Lifts the parameters (or the results, when <paramref name="results"/> is true) of <paramref name="function"/>.</summary>
    public static ComponentValue[] LiftFlatValues(LiftLowerContext cx, int maxFlat, CoreValueIterator values, ComponentFunctionType function, bool results)
    {
        var types = results ? function.ResultTypes : function.ParameterTypes;
        var flatCount = results ? function.FlatResultCount : function.FlatParameterCount;
        if (flatCount > maxFlat)
        {
            var pointer = values.NextPointer(cx);
            var tuple = results ? function.ResultTuple : function.ParameterTuple;
            CheckTuplePointer(cx, pointer, cx.GetLayout(tuple));
            return Load(cx, pointer, tuple).RecordFields;
        }

        var result = new ComponentValue[types.Length];
        for (var i = 0; i < types.Length; i++)
        {
            result[i] = LiftFlat(cx, values, types[i]);
        }

        return result;
    }

    private static void CheckTuplePointer(LiftLowerContext cx, ulong pointer, ComponentTypeLayout layout)
    {
        ComponentTrap.ThrowIf(pointer != AlignTo(pointer, layout.Alignment), "pointer not aligned");
        ComponentTrap.ThrowIf(pointer + layout.Size > cx.MemoryLength || pointer > cx.MemoryLength, "pointer out of bounds of memory");
    }

    /// <summary>Lowers the parameters (or the results, when <paramref name="results"/> is true) of <paramref name="function"/>.</summary>
    public static List<WasmValue> LowerFlatValues(LiftLowerContext cx, int maxFlat, ComponentValue[] values, ComponentFunctionType function, bool results, CoreValueIterator? outParameter = null)
    {
        var types = results ? function.ResultTypes : function.ParameterTypes;
        if (values.Length != types.Length)
            throw new WasmTypeMismatchException("The number of values does not match the type: " + types.Length.ToString(System.Globalization.CultureInfo.InvariantCulture) + " values are expected");

        var flatCount = results ? function.FlatResultCount : function.FlatParameterCount;
        var result = new List<WasmValue>(flatCount > maxFlat ? 1 : flatCount);
        if (flatCount > maxFlat)
        {
            var tuple = results ? function.ResultTuple : function.ParameterTuple;
            var layout = cx.GetLayout(tuple);
            ulong pointer;
            if (outParameter is null)
            {
                pointer = cx.Allocate(layout.Alignment, layout.Size);
                AddPointer(cx, result, pointer);
            }
            else
            {
                pointer = outParameter.NextPointer(cx);
                CheckTuplePointer(cx, pointer, layout);
            }

            Store(cx, ComponentValue.FromRecord(values), tuple, pointer);
            return result;
        }

        for (var i = 0; i < values.Length; i++)
        {
            LowerFlat(cx, values[i], types[i], result);
        }

        return result;
    }

    /// <summary>The kind of a core value type.</summary>
    public static CoreValKind GetKind(WasmValueType type) => type.Kind switch
    {
        WasmValueKind.I32 => CoreValKind.I32,
        WasmValueKind.I64 => CoreValKind.I64,
        WasmValueKind.F32 => CoreValKind.F32,
        WasmValueKind.F64 => CoreValKind.F64,
        WasmValueKind.V128 => CoreValKind.V128,
        _ => CoreValKind.Ref,
    };

    public static WasmValueType GetValueType(CoreValKind kind) => kind switch
    {
        CoreValKind.I32 => WasmValueType.I32,
        CoreValKind.I64 => WasmValueType.I64,
        CoreValKind.F32 => WasmValueType.F32,
        CoreValKind.F64 => WasmValueType.F64,
        CoreValKind.V128 => WasmValueType.V128,
        _ => WasmValueType.FuncRef,
    };
}
