using System.Runtime.InteropServices;

namespace Meziantou.Framework.WasmEngine;

/// <summary>The code of a value type or of a storage type (the packed types are only storage types).</summary>
internal enum ValueCode : byte
{
    I32,
    I64,
    F32,
    F64,
    V128,
    Ref,
    I8,
    I16,

    /// <summary>The bottom type of the validator (the operands of unreachable code).</summary>
    Bottom,

    /// <summary>
    /// The non-nullable reference to the bottom heap type of the validator, <c>(ref bot)</c>: a reference whose heap type is
    /// unknown, which an instruction of unreachable code gives from a <see cref="Bottom"/> operand.
    /// </summary>
    BottomRef,
}

/// <summary>
/// A value type, or a storage type of a field. A reference type has an abstract heap type, or a concrete heap type
/// (<see cref="Defined"/>, a canonical type of the runtime: two types are equal when their objects are the same).
/// </summary>
[StructLayout(LayoutKind.Auto)]
internal readonly struct ValType : IEquatable<ValType>
{
    public ValType(ValueCode code)
    {
        Code = code;
        Nullable = false;
        Heap = default;
        Defined = null;
    }

    public ValType(bool nullable, WasmHeapKind heap)
    {
        Code = ValueCode.Ref;
        Nullable = nullable;
        Heap = heap;
        Defined = null;
    }

    public ValType(bool nullable, DefinedType defined)
    {
        Code = ValueCode.Ref;
        Nullable = nullable;
        Heap = defined.Kind switch
        {
            CompositeKind.Func => WasmHeapKind.ConcreteFunc,
            CompositeKind.Struct => WasmHeapKind.ConcreteStruct,
            _ => WasmHeapKind.ConcreteArray,
        };
        Defined = defined;
    }

    public ValueCode Code { get; }

    public bool Nullable { get; }

    public WasmHeapKind Heap { get; }

    public DefinedType? Defined { get; }

    public static ValType I32 => new(ValueCode.I32);

    public static ValType I64 => new(ValueCode.I64);

    public static ValType F32 => new(ValueCode.F32);

    public static ValType F64 => new(ValueCode.F64);

    public static ValType V128 => new(ValueCode.V128);

    public static ValType Bottom => new(ValueCode.Bottom);

    public static ValType BottomRef => new(ValueCode.BottomRef);

    public static ValType FuncRef => new(nullable: true, WasmHeapKind.Func);

    public static ValType ExternRef => new(nullable: true, WasmHeapKind.Extern);

    public static ValType AnyRef => new(nullable: true, WasmHeapKind.Any);

    public static ValType ExnRef => new(nullable: true, WasmHeapKind.Exn);

    public bool IsRef => Code == ValueCode.Ref;

    public bool IsNumeric => Code is ValueCode.I32 or ValueCode.I64 or ValueCode.F32 or ValueCode.F64;

    public bool IsPacked => Code is ValueCode.I8 or ValueCode.I16;

    /// <summary>Whether the type has a default value (the numbers, the vectors and the nullable references).</summary>
    public bool IsDefaultable => Code != ValueCode.Ref || Nullable;

    /// <summary>The type of the values of a storage type (the packed types are i32).</summary>
    public ValType Unpacked => IsPacked ? I32 : this;

    /// <summary>The size of a storage type in bytes (the size of an array element).</summary>
    public int StorageSize => Code switch
    {
        ValueCode.I8 => 1,
        ValueCode.I16 => 2,
        ValueCode.I32 or ValueCode.F32 => 4,
        ValueCode.I64 or ValueCode.F64 => 8,
        ValueCode.V128 => 16,
        _ => 8,
    };

    public ValType AsNonNullable() => Code != ValueCode.Ref ? this : Defined is { } defined ? new ValType(nullable: false, defined) : new ValType(nullable: false, Heap);

    public ValType AsNullable() => Code != ValueCode.Ref ? this : Defined is { } defined ? new ValType(nullable: true, defined) : new ValType(nullable: true, Heap);

    public bool Equals(ValType other) => Code == other.Code && Nullable == other.Nullable && Heap == other.Heap && ReferenceEquals(Defined, other.Defined);

    public override bool Equals([System.Diagnostics.CodeAnalysis.NotNullWhen(true)] object? obj) => obj is ValType other && Equals(other);

    public override int GetHashCode() => HashCode.Combine(Code, Nullable, Heap, Defined);

    public static bool operator ==(ValType left, ValType right) => left.Equals(right);

    public static bool operator !=(ValType left, ValType right) => !left.Equals(right);

    /// <summary>The public description of the type (a concrete heap type is only described by its kind).</summary>
    public WasmValueType ToPublic() => Code switch
    {
        ValueCode.I32 or ValueCode.I8 or ValueCode.I16 => WasmValueType.I32,
        ValueCode.I64 => WasmValueType.I64,
        ValueCode.F32 => WasmValueType.F32,
        ValueCode.F64 => WasmValueType.F64,
        ValueCode.V128 => WasmValueType.V128,
        _ => new WasmValueType(WasmValueKind.Ref, Heap, Nullable),
    };

    /// <summary>The type of a public description: a concrete heap type cannot be described.</summary>
    /// <exception cref="NotSupportedException">The type has a concrete heap type.</exception>
    public static ValType FromPublic(WasmValueType type)
    {
        return type.Kind switch
        {
            WasmValueKind.I32 => I32,
            WasmValueKind.I64 => I64,
            WasmValueKind.F32 => F32,
            WasmValueKind.F64 => F64,
            WasmValueKind.V128 => V128,
            _ => type.Heap is WasmHeapKind.ConcreteFunc or WasmHeapKind.ConcreteArray or WasmHeapKind.ConcreteStruct or WasmHeapKind.ConcreteExn
                ? throw new NotSupportedException("A concrete heap type cannot be created from its description")
                : new ValType(type.Nullable, type.Heap),
        };
    }

    public override string ToString() => Code switch
    {
        ValueCode.I32 => "i32",
        ValueCode.I64 => "i64",
        ValueCode.F32 => "f32",
        ValueCode.F64 => "f64",
        ValueCode.V128 => "v128",
        ValueCode.I8 => "i8",
        ValueCode.I16 => "i16",
        ValueCode.Bottom => "bot",
        ValueCode.BottomRef => "(ref bot)",
        _ => "(ref " + (Nullable ? "null " : "") + (Defined is { } defined ? "$" + defined.Id.ToString(System.Globalization.CultureInfo.InvariantCulture) : Heap.ToString().ToLowerInvariant()) + ")",
    };
}

/// <summary>A field of a struct type or the element of an array type.</summary>
internal readonly record struct FieldType(ValType Type, bool Mutable);

internal enum CompositeKind : byte
{
    Func,
    Struct,
    Array,
}

/// <summary>A canonical defined type of a runtime (a function, struct or array type of a recursion group, with its supertype).</summary>
internal sealed class DefinedType
{
    private GcStructLayout? _layout;
    private int _elementSize;
    private WasmFunctionType? _publicFunctionType;
    private NumberKinds? _numberKinds;

    public DefinedType(int id, CompositeKind kind)
    {
        Id = id;
        Kind = kind;
    }

    /// <summary>A unique number in the runtime.</summary>
    public int Id { get; }

    public CompositeKind Kind { get; }

    /// <summary>The types of the recursion group of the type: the canonical group stays in the registry while one of its types is used.</summary>
    public DefinedType[] Group { get; set; } = [];

    public bool Final { get; set; } = true;

    public DefinedType? Super => Depth == 0 ? null : Supertypes[^1];

    /// <summary>The number of supertypes.</summary>
    public int Depth { get; private set; }

    /// <summary>The supertypes, from the root of the hierarchy to <see cref="Super"/>: a type is at the index of its depth.</summary>
    public DefinedType[] Supertypes { get; private set; } = [];

    public ValType[] Parameters { get; set; } = [];

    public ValType[] Results { get; set; } = [];

    /// <summary>The fields of a struct type, or the element of an array type.</summary>
    public FieldType[] Fields { get; set; } = [];

    public bool IsFunc => Kind == CompositeKind.Func;

    public bool IsStruct => Kind == CompositeKind.Struct;

    public bool IsArray => Kind == CompositeKind.Array;

    public FieldType Element => Fields[0];

    /// <summary>The size of an element of an array type in its objects (see <see cref="GcArray"/>), in bytes.</summary>
    public int ElementSize => _elementSize != 0 ? _elementSize : _elementSize = Element.Type.Code switch
    {
        ValueCode.I8 => 1,
        ValueCode.I16 => 2,
        ValueCode.I32 or ValueCode.F32 => 4,
        ValueCode.V128 => 16,
        _ => 8,
    };

    /// <summary>The positions of the fields of a struct type in its objects (see <see cref="GcStruct"/>).</summary>
    public GcStructLayout StructLayout => _layout ??= new GcStructLayout(Fields);

    public bool IsSubtypeOf(DefinedType other)
    {
        if (ReferenceEquals(this, other))
            return true;

        // The supertypes form a chain: the type is a subtype when the other type is at its depth in the chain
        var supertypes = Supertypes;
        var depth = other.Depth;
        return (uint)depth < (uint)supertypes.Length && ReferenceEquals(supertypes[depth], other);
    }

    /// <summary>Sets the supertype of a new type.</summary>
    public void SetSuper(DefinedType super)
    {
        Supertypes = [.. super.Supertypes, super];
        Depth = super.Depth + 1;
    }

    /// <summary>The public function type of a function type (keeps this type as its native type).</summary>
    public WasmFunctionType PublicFunctionType => _publicFunctionType ??= new WasmFunctionType(Array.ConvertAll(Parameters, type => type.ToPublic()), Array.ConvertAll(Results, type => type.ToPublic())) { Native = this };

    /// <summary>The kinds of the values of a function type, when they are numbers (computed once: the calls between the host and the functions read them).</summary>
    public NumberKinds NumberKinds => _numberKinds ??= new NumberKinds(this);

    public override string ToString() => Kind + "#" + Id.ToString(System.Globalization.CultureInfo.InvariantCulture);
}

/// <summary>
/// The positions of the fields of a struct type. A <see cref="FieldSlot"/> has a number and a reference: the numbers use the slots in the
/// order of the fields, and so do the references, independently. A vector uses the numbers of two consecutive slots. The
/// position of a field only depends on the previous fields, so the fields of a type are at the same positions in its subtypes.
/// </summary>
internal sealed class GcStructLayout
{
    public GcStructLayout(FieldType[] fields)
    {
        Fields = new GcFieldLayout[fields.Length];
        var numbers = 0;
        var references = 0;
        for (var i = 0; i < fields.Length; i++)
        {
            var type = fields[i].Type;
            if (type.IsRef)
            {
                Fields[i] = new GcFieldLayout(references, type.Code);
                references++;
            }
            else
            {
                Fields[i] = new GcFieldLayout(numbers, type.Code);
                numbers += type.Code == ValueCode.V128 ? 2 : 1;
            }
        }

        SlotCount = Math.Max(numbers, references);
    }

    /// <summary>The slots of the fields.</summary>
    public GcFieldLayout[] Fields { get; }

    /// <summary>The number of slots of an object.</summary>
    public int SlotCount { get; }
}

/// <summary>The slot of a field (the first one, for a vector), and its type.</summary>
[StructLayout(LayoutKind.Auto)]
internal readonly struct GcFieldLayout(int position, ValueCode code)
{
    public int Position { get; } = position;

    public ValueCode Code { get; } = code;
}

/// <summary>The kinds of the parameters and of the results of a function type (see <see cref="DefinedType.NumberKinds"/>).</summary>
internal sealed class NumberKinds(DefinedType type)
{
    /// <summary>The kinds of the parameters, or null when one of them is a vector or a reference.</summary>
    public WasmValueKind[]? Parameters { get; } = GetKinds(type.Parameters);

    /// <summary>The kinds of the results, or null when one of them is a vector or a reference.</summary>
    public WasmValueKind[]? Results { get; } = GetKinds(type.Results);

    private static WasmValueKind[]? GetKinds(ValType[] types)
    {
        var kinds = new WasmValueKind[types.Length];
        for (var i = 0; i < types.Length; i++)
        {
            WasmValueKind? kind = types[i].Code switch
            {
                ValueCode.I32 => WasmValueKind.I32,
                ValueCode.I64 => WasmValueKind.I64,
                ValueCode.F32 => WasmValueKind.F32,
                ValueCode.F64 => WasmValueKind.F64,
                _ => null,
            };

            if (kind is null)
                return null;

            kinds[i] = kind.GetValueOrDefault();
        }

        return kinds;
    }
}
