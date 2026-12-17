using System.Diagnostics.CodeAnalysis;
using System.Text;

namespace Meziantou.Framework.WebPlatform.Glsl;

/// <summary>The basic type of a GLSL type (the type of its components).</summary>
internal enum GlslBaseType : byte
{
    Void,
    Float,
    Int,
    UInt,
    Bool,
    Sampler,
    Struct,
}

/// <summary>A precision qualifier.</summary>
internal enum GlslPrecision : byte
{
    None,
    Low,
    Medium,
    High,
}

/// <summary>The GL enumerations of the types of the variables (WebGL <c>getActiveUniform</c>, <c>getActiveAttrib</c>).</summary>
internal static class GlslGLTypes
{
    public const int Float = 0x1406;
    public const int FloatVec2 = 0x8B50;
    public const int FloatVec3 = 0x8B51;
    public const int FloatVec4 = 0x8B52;
    public const int Int = 0x1404;
    public const int IntVec2 = 0x8B53;
    public const int IntVec3 = 0x8B54;
    public const int IntVec4 = 0x8B55;
    public const int Bool = 0x8B56;
    public const int BoolVec2 = 0x8B57;
    public const int BoolVec3 = 0x8B58;
    public const int BoolVec4 = 0x8B59;
    public const int FloatMat2 = 0x8B5A;
    public const int FloatMat3 = 0x8B5B;
    public const int FloatMat4 = 0x8B5C;
    public const int Sampler2D = 0x8B5E;
    public const int SamplerCube = 0x8B60;
    public const int UnsignedInt = 0x1405;
    public const int UnsignedIntVec2 = 0x8DC6;
    public const int UnsignedIntVec3 = 0x8DC7;
    public const int UnsignedIntVec4 = 0x8DC8;
    public const int FloatMat2x3 = 0x8B65;
    public const int FloatMat2x4 = 0x8B66;
    public const int FloatMat3x2 = 0x8B67;
    public const int FloatMat3x4 = 0x8B68;
    public const int FloatMat4x2 = 0x8B69;
    public const int FloatMat4x3 = 0x8B6A;
    public const int Sampler3D = 0x8B5F;
    public const int Sampler2DShadow = 0x8B62;
    public const int Sampler2DArray = 0x8DC1;
    public const int Sampler2DArrayShadow = 0x8DC4;
    public const int SamplerCubeShadow = 0x8DC5;
    public const int IntSampler2D = 0x8DCA;
    public const int IntSampler3D = 0x8DCB;
    public const int IntSamplerCube = 0x8DCC;
    public const int IntSampler2DArray = 0x8DCF;
    public const int UnsignedIntSampler2D = 0x8DD2;
    public const int UnsignedIntSampler3D = 0x8DD3;
    public const int UnsignedIntSamplerCube = 0x8DD4;
    public const int UnsignedIntSampler2DArray = 0x8DD7;

    /// <summary>Gets the dimension of the coordinates of a sampler: 2 (2D), 3 (3D, cube, 2D array).</summary>
    public static int GetSamplerCoordinateCount(int samplerType) => samplerType switch
    {
        Sampler2D or Sampler2DShadow or IntSampler2D or UnsignedIntSampler2D => 2,
        _ => 3,
    };

    /// <summary>Gets whether a sampler is a shadow (depth comparison) sampler.</summary>
    public static bool IsShadowSampler(int samplerType) => samplerType is Sampler2DShadow or SamplerCubeShadow or Sampler2DArrayShadow;

    /// <summary>Gets whether a sampler is a cube sampler.</summary>
    public static bool IsCubeSampler(int samplerType) => samplerType is SamplerCube or SamplerCubeShadow or IntSamplerCube or UnsignedIntSamplerCube;

    /// <summary>Gets whether a sampler is an array sampler.</summary>
    public static bool IsArraySampler(int samplerType) => samplerType is Sampler2DArray or Sampler2DArrayShadow or IntSampler2DArray or UnsignedIntSampler2DArray;

    /// <summary>Gets whether a sampler is a 3D sampler.</summary>
    public static bool Is3DSampler(int samplerType) => samplerType is Sampler3D or IntSampler3D or UnsignedIntSampler3D;

    /// <summary>Gets the basic type of the texels of a sampler (float, int or uint).</summary>
    public static GlslBaseType GetSamplerResultType(int samplerType) => samplerType switch
    {
        IntSampler2D or IntSampler3D or IntSamplerCube or IntSampler2DArray => GlslBaseType.Int,
        UnsignedIntSampler2D or UnsignedIntSampler3D or UnsignedIntSamplerCube or UnsignedIntSampler2DArray => GlslBaseType.UInt,
        _ => GlslBaseType.Float,
    };
}

/// <summary>A field of a structure.</summary>
internal sealed class GlslStructField(string name, GlslType type, GlslPrecision precision)
{
    public string Name { get; } = name;

    public GlslType Type { get; } = type;

    public GlslPrecision Precision { get; } = precision;

    /// <summary>The offset of the field, in slots, from the start of the structure.</summary>
    public int SlotOffset { get; set; }
}

/// <summary>The definition of a structure type.</summary>
internal sealed class GlslStructDefinition
{
    public GlslStructDefinition(string name, List<GlslStructField> fields)
    {
        Name = name;
        Fields = fields;
        // The sum saturates (like the size of an array) so that many large fields cannot wrap around the size limits
        var offset = 0L;
        foreach (var field in fields)
        {
            field.SlotOffset = (int)Math.Min(offset, int.MaxValue);
            offset += field.Type.SlotCount;
        }

        SlotCount = (int)Math.Min(offset, int.MaxValue);
    }

    public string Name { get; }

    public List<GlslStructField> Fields { get; }

    public int SlotCount { get; }

    /// <summary>Gets the index of a field, or -1.</summary>
    public int IndexOf(string name)
    {
        for (var i = 0; i < Fields.Count; i++)
        {
            if (Fields[i].Name == name)
                return i;
        }

        return -1;
    }
}

/// <summary>
/// A GLSL type: a scalar, a vector, a matrix (<see cref="Columns"/> columns of <see cref="Rows"/> components), a sampler or a
/// structure, or an array of one of them. A value occupies <see cref="SlotCount"/> 32-bit slots (the matrices are column-major).
/// </summary>
internal sealed class GlslType : IEquatable<GlslType>
{
    public static readonly GlslType Void = new(GlslBaseType.Void, 1, 1);
    public static readonly GlslType Float = new(GlslBaseType.Float, 1, 1);
    public static readonly GlslType Vec2 = new(GlslBaseType.Float, 2, 1);
    public static readonly GlslType Vec3 = new(GlslBaseType.Float, 3, 1);
    public static readonly GlslType Vec4 = new(GlslBaseType.Float, 4, 1);
    public static readonly GlslType Int = new(GlslBaseType.Int, 1, 1);
    public static readonly GlslType IVec2 = new(GlslBaseType.Int, 2, 1);
    public static readonly GlslType IVec3 = new(GlslBaseType.Int, 3, 1);
    public static readonly GlslType IVec4 = new(GlslBaseType.Int, 4, 1);
    public static readonly GlslType UInt = new(GlslBaseType.UInt, 1, 1);
    public static readonly GlslType UVec2 = new(GlslBaseType.UInt, 2, 1);
    public static readonly GlslType UVec3 = new(GlslBaseType.UInt, 3, 1);
    public static readonly GlslType UVec4 = new(GlslBaseType.UInt, 4, 1);
    public static readonly GlslType Bool = new(GlslBaseType.Bool, 1, 1);
    public static readonly GlslType BVec2 = new(GlslBaseType.Bool, 2, 1);
    public static readonly GlslType BVec3 = new(GlslBaseType.Bool, 3, 1);
    public static readonly GlslType BVec4 = new(GlslBaseType.Bool, 4, 1);

    private static readonly GlslType[] Matrices = CreateMatrices();
    private static readonly Dictionary<int, GlslType> Samplers = [];

    private GlslType(GlslBaseType baseType, int rows, int columns)
    {
        BaseType = baseType;
        Rows = rows;
        Columns = columns;
        SlotCount = baseType == GlslBaseType.Void ? 0 : rows * columns;
    }

    private GlslType(int samplerType)
    {
        BaseType = GlslBaseType.Sampler;
        Rows = 1;
        Columns = 1;
        SamplerType = samplerType;
        SlotCount = 1;
    }

    private GlslType(GlslStructDefinition structure)
    {
        BaseType = GlslBaseType.Struct;
        Rows = 1;
        Columns = 1;
        Struct = structure;
        SlotCount = structure.SlotCount;
    }

    private GlslType(GlslType element, int arrayLength)
    {
        BaseType = element.BaseType;
        Rows = element.Rows;
        Columns = element.Columns;
        SamplerType = element.SamplerType;
        Struct = element.Struct;
        ArrayLength = arrayLength;
        ElementType = element;
        SlotCount = (int)Math.Min((long)element.SlotCount * Math.Max(arrayLength, 0), int.MaxValue);
    }

    public GlslBaseType BaseType { get; }

    /// <summary>The number of components of a vector, or the number of rows of a matrix (1 for a scalar).</summary>
    public int Rows { get; }

    /// <summary>The number of columns of a matrix (1 otherwise).</summary>
    public int Columns { get; }

    /// <summary>The GL enumeration of a sampler type.</summary>
    public int SamplerType { get; }

    public GlslStructDefinition? Struct { get; }

    /// <summary>The length of an array type: 0 when the type is not an array, -1 for an unsized array.</summary>
    public int ArrayLength { get; }

    /// <summary>The type of the elements of an array type.</summary>
    public GlslType? ElementType { get; }

    /// <summary>The number of 32-bit slots of a value.</summary>
    public int SlotCount { get; }

    public bool IsArray => ArrayLength != 0;

    public bool IsMatrix => Columns > 1 && !IsArray;

    public bool IsVector => Rows > 1 && Columns == 1 && !IsArray;

    public bool IsScalar => Rows == 1 && Columns == 1 && !IsArray && BaseType is GlslBaseType.Float or GlslBaseType.Int or GlslBaseType.UInt or GlslBaseType.Bool;

    public bool IsNumeric => !IsArray && BaseType is GlslBaseType.Float or GlslBaseType.Int or GlslBaseType.UInt;

    public bool IsInteger => BaseType is GlslBaseType.Int or GlslBaseType.UInt;

    public bool IsBasic => !IsArray && BaseType is GlslBaseType.Float or GlslBaseType.Int or GlslBaseType.UInt or GlslBaseType.Bool;

    /// <summary>The number of components of a scalar, vector or matrix.</summary>
    public int ComponentCount => Rows * Columns;

    /// <summary>Gets whether the type is a sampler or a structure (or array) that contains one.</summary>
    public bool ContainsSampler => BaseType == GlslBaseType.Sampler || (Struct is not null && Struct.Fields.Exists(f => f.Type.ContainsSampler));

    /// <summary>Gets whether the type is an array or a structure that contains one.</summary>
    public bool ContainsArray => IsArray || (Struct is not null && Struct.Fields.Exists(f => f.Type.ContainsArray));

    /// <summary>Gets whether the type is (or contains) an integer type.</summary>
    public bool ContainsInteger => IsInteger || (Struct is not null && Struct.Fields.Exists(f => f.Type.ContainsInteger));

    /// <summary>Gets whether the type is (or contains) a boolean.</summary>
    public bool ContainsBool => BaseType == GlslBaseType.Bool || (Struct is not null && Struct.Fields.Exists(f => f.Type.ContainsBool));

    /// <summary>Gets a scalar or a vector type.</summary>
    public static GlslType GetVector(GlslBaseType baseType, int size) => (baseType, size) switch
    {
        (GlslBaseType.Float, 1) => Float,
        (GlslBaseType.Float, 2) => Vec2,
        (GlslBaseType.Float, 3) => Vec3,
        (GlslBaseType.Float, 4) => Vec4,
        (GlslBaseType.Int, 1) => Int,
        (GlslBaseType.Int, 2) => IVec2,
        (GlslBaseType.Int, 3) => IVec3,
        (GlslBaseType.Int, 4) => IVec4,
        (GlslBaseType.UInt, 1) => UInt,
        (GlslBaseType.UInt, 2) => UVec2,
        (GlslBaseType.UInt, 3) => UVec3,
        (GlslBaseType.UInt, 4) => UVec4,
        (GlslBaseType.Bool, 1) => Bool,
        (GlslBaseType.Bool, 2) => BVec2,
        (GlslBaseType.Bool, 3) => BVec3,
        (GlslBaseType.Bool, 4) => BVec4,
        _ => throw new ArgumentOutOfRangeException(nameof(size)),
    };

    /// <summary>Gets a matrix type of 2 to 4 columns and rows.</summary>
    public static GlslType GetMatrix(int columns, int rows) => Matrices[((columns - 2) * 3) + rows - 2];

    /// <summary>Gets a sampler type from its GL enumeration.</summary>
    public static GlslType GetSampler(int samplerType)
    {
        lock (Samplers)
        {
            if (!Samplers.TryGetValue(samplerType, out var type))
            {
                type = new GlslType(samplerType);
                Samplers.Add(samplerType, type);
            }

            return type;
        }
    }

    public static GlslType GetStruct(GlslStructDefinition structure) => new(structure);

    /// <summary>Gets the array type of this type (-1: unsized).</summary>
    public GlslType MakeArray(int length) => new(this, length);

    /// <summary>Gets the type of a component (the scalar type of a vector or a matrix).</summary>
    public GlslType ScalarType => GetVector(BaseType, 1);

    /// <summary>Gets the type of a column of a matrix.</summary>
    public GlslType ColumnType => GetVector(BaseType, Rows);

    /// <summary>Gets the type of the elements of an index expression: the element of an array, the column of a matrix, the component of a vector.</summary>
    public GlslType IndexedType => IsArray ? ElementType! : IsMatrix ? ColumnType : ScalarType;

    /// <summary>Gets the GL enumeration of the type (of the element of an array).</summary>
    public int GLType
    {
        get
        {
            if (BaseType == GlslBaseType.Sampler)
                return SamplerType;

            if (Columns > 1)
            {
                return (Columns, Rows) switch
                {
                    (2, 2) => GlslGLTypes.FloatMat2,
                    (3, 3) => GlslGLTypes.FloatMat3,
                    (4, 4) => GlslGLTypes.FloatMat4,
                    (2, 3) => GlslGLTypes.FloatMat2x3,
                    (2, 4) => GlslGLTypes.FloatMat2x4,
                    (3, 2) => GlslGLTypes.FloatMat3x2,
                    (3, 4) => GlslGLTypes.FloatMat3x4,
                    (4, 2) => GlslGLTypes.FloatMat4x2,
                    _ => GlslGLTypes.FloatMat4x3,
                };
            }

            return (BaseType, Rows) switch
            {
                (GlslBaseType.Float, 1) => GlslGLTypes.Float,
                (GlslBaseType.Float, 2) => GlslGLTypes.FloatVec2,
                (GlslBaseType.Float, 3) => GlslGLTypes.FloatVec3,
                (GlslBaseType.Float, _) => GlslGLTypes.FloatVec4,
                (GlslBaseType.Int, 1) => GlslGLTypes.Int,
                (GlslBaseType.Int, 2) => GlslGLTypes.IntVec2,
                (GlslBaseType.Int, 3) => GlslGLTypes.IntVec3,
                (GlslBaseType.Int, _) => GlslGLTypes.IntVec4,
                (GlslBaseType.UInt, 1) => GlslGLTypes.UnsignedInt,
                (GlslBaseType.UInt, 2) => GlslGLTypes.UnsignedIntVec2,
                (GlslBaseType.UInt, 3) => GlslGLTypes.UnsignedIntVec3,
                (GlslBaseType.UInt, _) => GlslGLTypes.UnsignedIntVec4,
                (GlslBaseType.Bool, 1) => GlslGLTypes.Bool,
                (GlslBaseType.Bool, 2) => GlslGLTypes.BoolVec2,
                (GlslBaseType.Bool, 3) => GlslGLTypes.BoolVec3,
                (GlslBaseType.Bool, _) => GlslGLTypes.BoolVec4,
                _ => 0,
            };
        }
    }

    public bool Equals([NotNullWhen(true)] GlslType? other)
    {
        if (ReferenceEquals(this, other))
            return true;

        if (other is null || BaseType != other.BaseType || Rows != other.Rows || Columns != other.Columns || SamplerType != other.SamplerType || ArrayLength != other.ArrayLength)
            return false;

        if (IsArray)
            return ElementType!.Equals(other.ElementType);

        return ReferenceEquals(Struct, other.Struct);
    }

    public override bool Equals([NotNullWhen(true)] object? obj) => obj is GlslType type && Equals(type);

    public override int GetHashCode() => HashCode.Combine(BaseType, Rows, Columns, SamplerType, ArrayLength, Struct);

    /// <summary>Gets whether two types of different shaders are the same: the structures are compared by name and fields.</summary>
    public static bool AreEquivalent(GlslType a, GlslType b)
    {
        if (a.BaseType != b.BaseType || a.Rows != b.Rows || a.Columns != b.Columns || a.SamplerType != b.SamplerType || a.ArrayLength != b.ArrayLength)
            return false;

        if (a.IsArray)
            return AreEquivalent(a.ElementType!, b.ElementType!);

        if (a.Struct is null || b.Struct is null)
            return a.Struct is null && b.Struct is null;

        if (a.Struct.Name != b.Struct.Name || a.Struct.Fields.Count != b.Struct.Fields.Count)
            return false;

        for (var i = 0; i < a.Struct.Fields.Count; i++)
        {
            var fa = a.Struct.Fields[i];
            var fb = b.Struct.Fields[i];
            if (fa.Name != fb.Name || !AreEquivalent(fa.Type, fb.Type))
                return false;
        }

        return true;
    }

    public override string ToString()
    {
        if (IsArray)
            return ElementType + "[" + (ArrayLength < 0 ? "" : ArrayLength.ToString(System.Globalization.CultureInfo.InvariantCulture)) + "]";

        switch (BaseType)
        {
            case GlslBaseType.Void:
                return "void";
            case GlslBaseType.Struct:
                return Struct!.Name;
            case GlslBaseType.Sampler:
                return GetSamplerName(SamplerType);
        }

        if (Columns > 1)
            return Columns == Rows ? "mat" + Columns.ToString(System.Globalization.CultureInfo.InvariantCulture) : "mat" + Columns.ToString(System.Globalization.CultureInfo.InvariantCulture) + "x" + Rows.ToString(System.Globalization.CultureInfo.InvariantCulture);

        var prefix = BaseType switch
        {
            GlslBaseType.Float => "",
            GlslBaseType.Int => "i",
            GlslBaseType.UInt => "u",
            _ => "b",
        };

        if (Rows == 1)
        {
            return BaseType switch
            {
                GlslBaseType.Float => "float",
                GlslBaseType.Int => "int",
                GlslBaseType.UInt => "uint",
                _ => "bool",
            };
        }

        var sb = new StringBuilder(prefix);
        sb.Append("vec").Append(Rows.ToString(System.Globalization.CultureInfo.InvariantCulture));
        return sb.ToString();
    }

    private static string GetSamplerName(int samplerType) => samplerType switch
    {
        GlslGLTypes.Sampler2D => "sampler2D",
        GlslGLTypes.SamplerCube => "samplerCube",
        GlslGLTypes.Sampler3D => "sampler3D",
        GlslGLTypes.Sampler2DShadow => "sampler2DShadow",
        GlslGLTypes.Sampler2DArray => "sampler2DArray",
        GlslGLTypes.Sampler2DArrayShadow => "sampler2DArrayShadow",
        GlslGLTypes.SamplerCubeShadow => "samplerCubeShadow",
        GlslGLTypes.IntSampler2D => "isampler2D",
        GlslGLTypes.IntSampler3D => "isampler3D",
        GlslGLTypes.IntSamplerCube => "isamplerCube",
        GlslGLTypes.IntSampler2DArray => "isampler2DArray",
        GlslGLTypes.UnsignedIntSampler2D => "usampler2D",
        GlslGLTypes.UnsignedIntSampler3D => "usampler3D",
        GlslGLTypes.UnsignedIntSamplerCube => "usamplerCube",
        _ => "usampler2DArray",
    };

    private static GlslType[] CreateMatrices()
    {
        var result = new GlslType[9];
        for (var columns = 2; columns <= 4; columns++)
        {
            for (var rows = 2; rows <= 4; rows++)
                result[((columns - 2) * 3) + rows - 2] = new GlslType(GlslBaseType.Float, rows, columns);
        }

        return result;
    }
}
