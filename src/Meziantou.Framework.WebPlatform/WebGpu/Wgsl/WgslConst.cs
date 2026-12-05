#pragma warning disable MA0048 // File name must match type name: the values of the const-expressions
namespace Meziantou.Framework.WebPlatform.Wgsl;

/// <summary>
/// A value computed at shader-creation or pipeline-creation time (https://gpuweb.github.io/gpuweb/wgsl/#const-expr): a scalar
/// or a composite (vector, matrix, array, structure).
/// </summary>
internal abstract class WgslConst
{
    protected WgslConst(WgslType type) => Type = type;

    public WgslType Type { get; }

    /// <summary>Writes the 32-bit components of the value (the representation of the registers of the interpreter).</summary>
    public abstract void WriteComponents(Span<uint> destination);

    /// <summary>Returns the components of a vector, the columns of a matrix, the elements of an array or the members of a structure.</summary>
    public abstract WgslConst GetElement(int index);

    public abstract bool ValueEquals(WgslConst other);

    public uint[] ToComponents()
    {
        var components = new uint[Type.ComponentCount];
        WriteComponents(components);
        return components;
    }

    /// <summary>Creates the zero value of a constructible type (https://gpuweb.github.io/gpuweb/wgsl/#zero-value).</summary>
    public static WgslConst Zero(WgslType type) => type switch
    {
        WgslScalarType scalar => WgslScalarConst.Create(scalar, 0),
        WgslVectorType vector => new WgslCompositeConst(type, Repeat(Zero(vector.Element), vector.Size)),
        WgslMatrixType matrix => new WgslCompositeConst(type, Repeat(Zero(matrix.ColumnType), matrix.Columns)),
        WgslArrayType { Count: { } count } array => new WgslCompositeConst(type, Repeat(Zero(array.Element), count)),
        WgslStructType structure => new WgslCompositeConst(type, structure.Members.ConvertAll(member => Zero(member.Type)).ToArray()),
        WgslAtomicType atomic => WgslScalarConst.Create(atomic.Element, 0),
        _ => throw new ArgumentException($"The type {type.Name} has no zero value", nameof(type)),
    };

    private static WgslConst[] Repeat(WgslConst value, int count)
    {
        var values = new WgslConst[count];
        Array.Fill(values, value);
        return values;
    }

    /// <summary>Creates a value from its 32-bit components (the inverse of <see cref="WriteComponents"/>).</summary>
    public static WgslConst FromComponents(WgslType type, ReadOnlySpan<uint> components)
    {
        switch (type)
        {
            case WgslScalarType scalar:
                return WgslScalarConst.FromBits(scalar, components[0]);
            case WgslAtomicType atomic:
                return WgslScalarConst.FromBits(atomic.Element, components[0]);
            case WgslVectorType vector:
            {
                var elements = new WgslConst[vector.Size];
                for (var i = 0; i < elements.Length; i++)
                {
                    elements[i] = WgslScalarConst.FromBits(vector.Element, components[i]);
                }

                return new WgslCompositeConst(type, elements);
            }

            case WgslMatrixType matrix:
            {
                var elements = new WgslConst[matrix.Columns];
                for (var i = 0; i < elements.Length; i++)
                {
                    elements[i] = FromComponents(matrix.ColumnType, components.Slice(i * matrix.Rows, matrix.Rows));
                }

                return new WgslCompositeConst(type, elements);
            }

            case WgslArrayType array:
            {
                var count = array.Count ?? array.ResolvedCount ?? 0;
                var size = array.Element.ComponentCount;
                var elements = new WgslConst[count];
                for (var i = 0; i < elements.Length; i++)
                {
                    elements[i] = FromComponents(array.Element, components.Slice(i * size, size));
                }

                return new WgslCompositeConst(type, elements);
            }

            case WgslStructType structure:
            {
                _ = structure.ComponentCount;
                var elements = new WgslConst[structure.Members.Count];
                for (var i = 0; i < elements.Length; i++)
                {
                    var member = structure.Members[i];
                    elements[i] = FromComponents(member.Type, components.Slice(member.ComponentOffset, member.Type.ComponentCount));
                }

                return new WgslCompositeConst(type, elements);
            }

            default:
                throw new ArgumentException($"The type {type.Name} has no value", nameof(type));
        }
    }
}

/// <summary>
/// A scalar value. The integers (abstract-int, i32, u32) are stored in <see cref="Int"/>, the floating point numbers
/// (abstract-float, f32, f16) in <see cref="Float"/> (already rounded to their type), the booleans in <see cref="Bool"/>.
/// </summary>
internal sealed class WgslScalarConst : WgslConst
{
    private WgslScalarConst(WgslScalarType type, long intValue, double floatValue, bool boolValue)
        : base(type)
    {
        Int = intValue;
        Float = floatValue;
        Bool = boolValue;
    }

    public new WgslScalarType Type => (WgslScalarType)base.Type;

    public long Int { get; }

    public double Float { get; }

    public bool Bool { get; }

    /// <summary>The value as a double (for the integers and the floats).</summary>
    public double AsDouble => Type.Kind switch
    {
        WgslScalarKind.Bool => Bool ? 1 : 0,
        WgslScalarKind.AbstractFloat or WgslScalarKind.F32 or WgslScalarKind.F16 => Float,
        _ => Int,
    };

    public static WgslScalarConst Create(WgslScalarType type, double value) => type.Kind switch
    {
        WgslScalarKind.Bool => new WgslScalarConst(type, 0, 0, value != 0),
        WgslScalarKind.AbstractFloat => new WgslScalarConst(type, 0, value, boolValue: false),
        WgslScalarKind.F32 => new WgslScalarConst(type, 0, (float)value, boolValue: false),
        WgslScalarKind.F16 => new WgslScalarConst(type, 0, (double)(Half)value, boolValue: false),
        WgslScalarKind.I32 => new WgslScalarConst(type, unchecked((int)(long)value), 0, boolValue: false),
        WgslScalarKind.U32 => new WgslScalarConst(type, unchecked((uint)(long)value), 0, boolValue: false),
        _ => new WgslScalarConst(type, (long)value, 0, boolValue: false),
    };

    public static WgslScalarConst CreateInt(WgslScalarType type, long value) => type.Kind switch
    {
        WgslScalarKind.I32 => new WgslScalarConst(type, unchecked((int)value), 0, boolValue: false),
        WgslScalarKind.U32 => new WgslScalarConst(type, unchecked((uint)value), 0, boolValue: false),
        WgslScalarKind.AbstractInt => new WgslScalarConst(type, value, 0, boolValue: false),
        _ => Create(type, value),
    };

    public static WgslScalarConst CreateBool(bool value) => new(WgslScalarType.Bool, 0, 0, value);

    /// <summary>Creates a value from the bits of a register.</summary>
    public static WgslScalarConst FromBits(WgslScalarType type, uint bits) => type.Kind switch
    {
        WgslScalarKind.Bool => CreateBool(bits != 0),
        WgslScalarKind.I32 => CreateInt(type, unchecked((int)bits)),
        WgslScalarKind.U32 => CreateInt(type, bits),
        _ => Create(type, BitConverter.Int32BitsToSingle(unchecked((int)bits))),
    };

    /// <summary>The bits of the value in a register (f16 values are stored as f32).</summary>
    public uint ToBits() => Type.Kind switch
    {
        WgslScalarKind.Bool => Bool ? 1u : 0u,
        WgslScalarKind.I32 or WgslScalarKind.U32 or WgslScalarKind.AbstractInt => unchecked((uint)Int),
        _ => unchecked((uint)BitConverter.SingleToInt32Bits((float)Float)),
    };

    public override void WriteComponents(Span<uint> destination) => destination[0] = ToBits();

    public override WgslConst GetElement(int index) => throw new InvalidOperationException("A scalar has no element");

    public override bool ValueEquals(WgslConst other) => other is WgslScalarConst scalar && scalar.Type.Equals(Type) && scalar.Int == Int && scalar.Bool == Bool
        && (scalar.Float.Equals(Float) || (scalar.Float == 0 && Float == 0));

    public override string ToString() => Type.Kind switch
    {
        WgslScalarKind.Bool => Bool ? "true" : "false",
        WgslScalarKind.AbstractFloat or WgslScalarKind.F32 or WgslScalarKind.F16 => Float.ToString("R", System.Globalization.CultureInfo.InvariantCulture),
        _ => Int.ToString(System.Globalization.CultureInfo.InvariantCulture),
    };
}

/// <summary>A vector (its components), a matrix (its columns), an array (its elements) or a structure (its members).</summary>
internal sealed class WgslCompositeConst(WgslType type, WgslConst[] elements) : WgslConst(type)
{
    public WgslConst[] Elements { get; } = elements;

    public override void WriteComponents(Span<uint> destination)
    {
        var offset = 0;
        foreach (var element in Elements)
        {
            var count = element.Type.ComponentCount;
            element.WriteComponents(destination.Slice(offset, count));
            offset += count;
        }
    }

    public override WgslConst GetElement(int index) => Elements[index];

    public override bool ValueEquals(WgslConst other)
    {
        if (other is not WgslCompositeConst composite || !composite.Type.Equals(Type) || composite.Elements.Length != Elements.Length)
            return false;

        for (var i = 0; i < Elements.Length; i++)
        {
            if (!Elements[i].ValueEquals(composite.Elements[i]))
                return false;
        }

        return true;
    }

    public override string ToString() => $"{Type.Name}({string.Join(", ", (IEnumerable<WgslConst>)Elements)})";
}
