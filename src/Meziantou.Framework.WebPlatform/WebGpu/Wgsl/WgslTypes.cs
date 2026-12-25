#pragma warning disable MA0048 // File name must match type name: the types of WGSL
using System.Diagnostics.CodeAnalysis;
using System.Text;

namespace Meziantou.Framework.WebPlatform.Wgsl;

/// <summary>The address spaces (https://gpuweb.github.io/gpuweb/wgsl/#address-spaces).</summary>
internal enum WgslAddressSpace : byte
{
    Function,
    Private,
    Workgroup,
    Uniform,
    Storage,

    /// <summary>The address space of the textures and the samplers.</summary>
    Handle,

    /// <summary>The address space of the immediate data (https://gpuweb.github.io/gpuweb/wgsl/#address-spaces-immediate).</summary>
    Immediate,
}

/// <summary>The access modes (https://gpuweb.github.io/gpuweb/wgsl/#access-mode).</summary>
internal enum WgslAccessMode : byte
{
    Read,
    Write,
    ReadWrite,
}

/// <summary>The scalar types (https://gpuweb.github.io/gpuweb/wgsl/#scalar-types).</summary>
internal enum WgslScalarKind : byte
{
    Bool,
    AbstractInt,
    AbstractFloat,
    I32,
    U32,
    F32,
    F16,
}

/// <summary>A type of WGSL (https://gpuweb.github.io/gpuweb/wgsl/#types). Types compare by structure, except the structures.</summary>
internal abstract class WgslType : IEquatable<WgslType>
{
    /// <summary>The name of the type, as written in WGSL.</summary>
    public abstract string Name { get; }

    /// <summary>The number of 32-bit components of a value of the type in the registers of the interpreter.</summary>
    public abstract int ComponentCount { get; }

    /// <summary>Whether the type is constructible (https://gpuweb.github.io/gpuweb/wgsl/#constructible).</summary>
    public virtual bool IsConstructible => false;

    /// <summary>Whether the type is storable (https://gpuweb.github.io/gpuweb/wgsl/#storable).</summary>
    public virtual bool IsStorable => false;

    /// <summary>Whether the type is host-shareable (https://gpuweb.github.io/gpuweb/wgsl/#host-shareable).</summary>
    public virtual bool IsHostShareable => false;

    /// <summary>Whether the type has a creation-fixed footprint (https://gpuweb.github.io/gpuweb/wgsl/#creation-fixed-footprint).</summary>
    public virtual bool HasCreationFixedFootprint => IsStorable;

    /// <summary>Whether the type has a fixed footprint (https://gpuweb.github.io/gpuweb/wgsl/#fixed-footprint).</summary>
    public virtual bool HasFixedFootprint => HasCreationFixedFootprint;

    /// <summary>Whether the type is abstract or contains an abstract type.</summary>
    public virtual bool IsAbstract => false;

    /// <summary>The number of arrays and structures nested in the type, itself included.</summary>
    public virtual int NestingDepth => 0;

    /// <summary>The scalar type of a scalar, vector or matrix, or null.</summary>
    public virtual WgslScalarType? ScalarType => null;

    public abstract bool Equals([NotNullWhen(true)] WgslType? other);

    public override bool Equals([NotNullWhen(true)] object? obj) => Equals(obj as WgslType);

    public abstract override int GetHashCode();

    public override string ToString() => Name;

    public static bool operator ==(WgslType? left, WgslType? right) => left is null ? right is null : left.Equals(right);

    public static bool operator !=(WgslType? left, WgslType? right) => !(left == right);
}

internal sealed class WgslScalarType : WgslType
{
    public static readonly WgslScalarType Bool = new(WgslScalarKind.Bool);
    public static readonly WgslScalarType AbstractInt = new(WgslScalarKind.AbstractInt);
    public static readonly WgslScalarType AbstractFloat = new(WgslScalarKind.AbstractFloat);
    public static readonly WgslScalarType I32 = new(WgslScalarKind.I32);
    public static readonly WgslScalarType U32 = new(WgslScalarKind.U32);
    public static readonly WgslScalarType F32 = new(WgslScalarKind.F32);
    public static readonly WgslScalarType F16 = new(WgslScalarKind.F16);

    private WgslScalarType(WgslScalarKind kind) => Kind = kind;

    public WgslScalarKind Kind { get; }

    public override string Name => Kind switch
    {
        WgslScalarKind.Bool => "bool",
        WgslScalarKind.AbstractInt => "abstract-int",
        WgslScalarKind.AbstractFloat => "abstract-float",
        WgslScalarKind.I32 => "i32",
        WgslScalarKind.U32 => "u32",
        WgslScalarKind.F32 => "f32",
        _ => "f16",
    };

    public override int ComponentCount => 1;

    public override bool IsConstructible => true;

    public override bool IsStorable => !IsAbstract;

    public override bool IsHostShareable => Kind is WgslScalarKind.I32 or WgslScalarKind.U32 or WgslScalarKind.F32 or WgslScalarKind.F16;

    public override bool IsAbstract => Kind is WgslScalarKind.AbstractInt or WgslScalarKind.AbstractFloat;

    public override WgslScalarType ScalarType => this;

    public bool IsFloat => Kind is WgslScalarKind.AbstractFloat or WgslScalarKind.F32 or WgslScalarKind.F16;

    public bool IsInteger => Kind is WgslScalarKind.AbstractInt or WgslScalarKind.I32 or WgslScalarKind.U32;

    public bool IsSigned => Kind is WgslScalarKind.AbstractInt or WgslScalarKind.I32 or WgslScalarKind.AbstractFloat or WgslScalarKind.F32 or WgslScalarKind.F16;

    /// <summary>The size in bytes of the type in a host-shareable buffer.</summary>
    public int ByteSize => Kind == WgslScalarKind.F16 ? 2 : 4;

    public override bool Equals(WgslType? other) => ReferenceEquals(this, other);

    public override int GetHashCode() => (int)Kind;
}

internal sealed class WgslVectorType(int size, WgslScalarType element) : WgslType
{
    public int Size { get; } = size;

    public WgslScalarType Element { get; } = element;

    public override string Name => $"vec{Size}<{Element.Name}>";

    public override int ComponentCount => Size;

    public override bool IsConstructible => true;

    public override bool IsStorable => !IsAbstract;

    public override bool IsHostShareable => Element.IsHostShareable;

    public override bool IsAbstract => Element.IsAbstract;

    public override WgslScalarType ScalarType => Element;

    public override bool Equals(WgslType? other) => other is WgslVectorType vector && vector.Size == Size && vector.Element.Equals(Element);

    public override int GetHashCode() => HashCode.Combine(1, Size, Element);
}

internal sealed class WgslMatrixType(int columns, int rows, WgslScalarType element) : WgslType
{
    public int Columns { get; } = columns;

    public int Rows { get; } = rows;

    public WgslScalarType Element { get; } = element;

    public WgslVectorType ColumnType => new(Rows, Element);

    public override string Name => $"mat{Columns}x{Rows}<{Element.Name}>";

    public override int ComponentCount => Columns * Rows;

    public override bool IsConstructible => true;

    public override bool IsStorable => !IsAbstract;

    public override bool IsHostShareable => Element.IsHostShareable;

    public override bool IsAbstract => Element.IsAbstract;

    public override WgslScalarType ScalarType => Element;

    public override bool Equals(WgslType? other) => other is WgslMatrixType matrix && matrix.Columns == Columns && matrix.Rows == Rows && matrix.Element.Equals(Element);

    public override int GetHashCode() => HashCode.Combine(2, Columns, Rows, Element);
}

internal sealed class WgslAtomicType(WgslScalarType element, bool isVector = false) : WgslType
{
    /// <summary>The type of the components: i32 or u32.</summary>
    public WgslScalarType Element { get; } = element;

    /// <summary>
    /// Whether the atomic is <c>atomic&lt;vec2&lt;u32&gt;&gt;</c> (the atomic_vec2u_min_max extension): a 64-bit unsigned integer whose
    /// component 0 holds the 32 least significant bits.
    /// </summary>
    public bool IsVector { get; } = isVector;

    /// <summary>The type of the value of the atomic.</summary>
    public WgslType ValueType => IsVector ? new WgslVectorType(2, Element) : Element;

    public override string Name => $"atomic<{ValueType.Name}>";

    public override int ComponentCount => IsVector ? 2 : 1;

    public override bool IsStorable => true;

    public override bool IsHostShareable => true;

    public override bool Equals(WgslType? other) => other is WgslAtomicType atomic && atomic.Element.Equals(Element) && atomic.IsVector == IsVector;

    public override int GetHashCode() => HashCode.Combine(3, Element, IsVector);
}

/// <summary>
/// An array type (https://gpuweb.github.io/gpuweb/wgsl/#array-types): fixed-size (with a constant count, or an override count
/// for the workgroup variables), or runtime-sized.
/// </summary>
internal sealed class WgslArrayType : WgslType
{
    public WgslArrayType(WgslType element, int? count, WgslExpression? overrideCount = null)
    {
        Element = element;
        Count = count;
        OverrideCount = overrideCount;
        NestingDepth = element.NestingDepth + 1;
    }

    public WgslType Element { get; }

    public override int NestingDepth { get; }

    /// <summary>The element count, or null for a runtime-sized array or an array sized by an override expression.</summary>
    public int? Count { get; }

    /// <summary>The override expression of the element count (https://gpuweb.github.io/gpuweb/wgsl/#fixed-size-array).</summary>
    public WgslExpression? OverrideCount { get; }

    public bool IsRuntimeSized => Count is null && OverrideCount is null;

    public override string Name => Count is { } count ? $"array<{Element.Name}, {count}>" : OverrideCount is not null ? $"array<{Element.Name}, override>" : $"array<{Element.Name}>";

    public override int ComponentCount => (int)Math.Min((long)(Count ?? 0) * Element.ComponentCount, int.MaxValue);

    public override bool IsConstructible => Count is not null && Element.IsConstructible;

    public override bool IsStorable => Element.IsStorable;

    public override bool IsHostShareable => Element.IsHostShareable;

    // The size of an array sized by an override is known at the pipeline creation (https://gpuweb.github.io/gpuweb/wgsl/#fixed-footprint)
    public override bool HasCreationFixedFootprint => Count is not null && Element.HasCreationFixedFootprint;

    public override bool HasFixedFootprint => !IsRuntimeSized && Element.HasFixedFootprint;

    public override bool IsAbstract => Element.IsAbstract;

    // Two arrays sized by overrides are the same type when their element counts are identifiers of the same override
    // (https://gpuweb.github.io/gpuweb/wgsl/#array-types)
    public override bool Equals(WgslType? other) => other is WgslArrayType array && array.Element.Equals(Element) && array.Count == Count
        && (ReferenceEquals(array.OverrideCount, OverrideCount) || IsSameOverride(array.OverrideCount, OverrideCount));

    private static bool IsSameOverride(WgslExpression? left, WgslExpression? right)
        => left is WgslIdentifierExpression { Resolved: { } leftOverride } && right is WgslIdentifierExpression { Resolved: { } rightOverride } && ReferenceEquals(leftOverride, rightOverride);

    public override int GetHashCode() => HashCode.Combine(4, Element, Count);
}

internal sealed class WgslStructMember
{
    public required string Name { get; init; }

    public required WgslType Type { get; init; }

    public int Index { get; init; }

    public int Offset { get; set; }

    public int Align { get; set; }

    public int Size { get; set; }

    /// <summary>The index of the first component of the member in the registers of a value of the structure.</summary>
    public int ComponentOffset { get; set; }

    public int? Location { get; set; }

    public string? Builtin { get; set; }

    public WgslInterpolation? Interpolation { get; set; }

    public bool Invariant { get; set; }

    public int? BlendSource { get; set; }

    public WgslStructMemberDeclaration? Declaration { get; init; }
}

/// <summary>A structure type (https://gpuweb.github.io/gpuweb/wgsl/#struct-types): compared by identity.</summary>
internal sealed class WgslStructType(string name, bool isBuiltin = false) : WgslType
{
    private int _componentCount = -1;
    private int _nestingDepth = 1;
    private bool _isConstructible = true;
    private bool _isStorable = true;
    private bool _isHostShareable = true;
    private bool _hasCreationFixedFootprint = true;
    private bool _hasFixedFootprint = true;
    private bool _isAbstract;
    private WgslConst? _zero;

    public override string Name { get; } = name;

    /// <summary>The members, added with <see cref="AddMember"/>.</summary>
    public List<WgslStructMember> Members { get; } = [];

    /// <summary>A predeclared structure (the results of frexp, modf and atomicCompareExchangeWeak), which has no name in WGSL.</summary>
    public bool IsBuiltin { get; } = isBuiltin;

    public int Align { get; set; }

    public int Size { get; set; }

    public WgslStructDeclaration? Declaration { get; init; }

    public override int NestingDepth => _nestingDepth;

    /// <summary>
    /// Adds a member. The properties of the structure are updated from the ones of the type of the member, which is resolved:
    /// computing them again at each use would visit the nested structures a number of times exponential in their depth.
    /// </summary>
    public void AddMember(WgslStructMember member)
    {
        var type = member.Type;
        Members.Add(member);
        _nestingDepth = Math.Max(_nestingDepth, type.NestingDepth + 1);
        _isConstructible &= type.IsConstructible;
        _isStorable &= type.IsStorable;
        _isHostShareable &= type.IsHostShareable;
        _hasCreationFixedFootprint &= type.HasCreationFixedFootprint;
        _hasFixedFootprint &= type.HasFixedFootprint;
        _isAbstract |= type.IsAbstract;
        IsImmediateStoreType &= WgslChecker.IsImmediateStoreType(type);
        ContainsAtomic |= WgslChecker.ContainsAtomic(type);
        ContainsOverrideSizedArray |= WgslChecker.ContainsOverrideSizedArray(type);
    }

    public override int ComponentCount
    {
        get
        {
            if (_componentCount < 0)
            {
                // The count saturates at int.MaxValue: the members can be arrays of up to int.MaxValue components each, and a
                // structure that large is rejected by the limits that read the count (it must not wrap to a negative value)
                var count = 0L;
                foreach (var member in Members)
                {
                    member.ComponentOffset = (int)Math.Min(count, int.MaxValue);
                    count += member.Type.ComponentCount;
                }

                _componentCount = (int)Math.Min(count, int.MaxValue);
            }

            return _componentCount;
        }
    }

    /// <summary>Recomputes the component offsets (after the resolution of an override-sized array).</summary>
    public void InvalidateComponentCount() => _componentCount = -1;

    public override bool IsConstructible => _isConstructible;

    public override bool IsStorable => _isStorable;

    public override bool IsHostShareable => _isHostShareable;

    public override bool HasCreationFixedFootprint => _hasCreationFixedFootprint;

    public override bool HasFixedFootprint => _hasFixedFootprint;

    public override bool IsAbstract => _isAbstract;

    /// <summary>Whether the structure can be the store type of the immediate data (see <see cref="WgslChecker.IsImmediateStoreType"/>).</summary>
    public bool IsImmediateStoreType { get; private set; } = true;

    public bool ContainsAtomic { get; private set; }

    public bool ContainsOverrideSizedArray { get; private set; }

    /// <summary>Whether the members follow the constraints of the storage layout: the layout check visits each structure once.</summary>
    public bool HasValidStorageLayout { get; set; }

    /// <summary>Whether the members follow the constraints of the uniform layout (the arrays and the structures are aligned on 16 bytes).</summary>
    public bool HasValidUniformLayout { get; set; }

    /// <summary>The zero value: the nested structures of the same type share it.</summary>
    public WgslConst Zero => _zero ??= new WgslCompositeConst(this, Members.ConvertAll(static member => WgslConst.Zero(member.Type)).ToArray());

    public WgslStructMember? GetMember(string name) => Members.Find(member => member.Name == name);

    public override bool Equals(WgslType? other) => ReferenceEquals(this, other);

    public override int GetHashCode() => System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(this);
}

/// <summary>A pointer type (https://gpuweb.github.io/gpuweb/wgsl/#ref-ptr-types).</summary>
internal sealed class WgslPointerType(WgslAddressSpace addressSpace, WgslType storeType, WgslAccessMode accessMode) : WgslType
{
    public WgslAddressSpace AddressSpace { get; } = addressSpace;

    public WgslType StoreType { get; } = storeType;

    public WgslAccessMode AccessMode { get; } = accessMode;

    public override string Name => $"ptr<{WgslNames.Format(AddressSpace)}, {StoreType.Name}, {WgslNames.Format(AccessMode)}>";

    /// <summary>
    /// A pointer is two registers: the region and the offset of the memory location, and a third one, the end of the memory
    /// view in the region, when the size of the store type is known at runtime (a buffer, a runtime-sized array).
    /// </summary>
    public override int ComponentCount => GetComponentCount(StoreType);

    /// <summary>The registers of a pointer or a reference to a store type.</summary>
    public static int GetComponentCount(WgslType storeType) => HasEnd(storeType) ? 3 : 2;

    /// <summary>Whether a memory view of the type has its end in its pointers: a buffer, a runtime-sized array, or a structure ending with one.</summary>
    public static bool HasEnd(WgslType storeType) => storeType switch
    {
        WgslBufferType => true,
        WgslArrayType array => array.IsRuntimeSized,
        WgslStructType structure => structure.Members.Count > 0 && structure.Members[^1].Type is WgslArrayType { IsRuntimeSized: true },
        _ => false,
    };

    public override bool Equals(WgslType? other) => other is WgslPointerType pointer && pointer.AddressSpace == AddressSpace && pointer.StoreType.Equals(StoreType) && pointer.AccessMode == AccessMode;

    public override int GetHashCode() => HashCode.Combine(5, AddressSpace, StoreType, AccessMode);
}

/// <summary>
/// A buffer type (https://gpuweb.github.io/gpuweb/wgsl/#buffer-types): bytes that the buffer_view built-in functions view as
/// other host-shareable types. The size is a const-expression, an override-expression, or the size of the binding.
/// </summary>
internal sealed class WgslBufferType(int? size, WgslExpression? overrideSize = null) : WgslType
{
    public static readonly WgslBufferType RuntimeSized = new(size: null);

    /// <summary>The size of a buffer sized by a const-expression.</summary>
    public int? Size { get; } = size;

    /// <summary>The override-expression of the size (https://gpuweb.github.io/gpuweb/wgsl/#fixed-size-buffer).</summary>
    public WgslExpression? OverrideSize { get; } = overrideSize;

    public bool IsRuntimeSized => Size is null && OverrideSize is null;

    public override string Name => Size is { } size ? $"buffer<{size}>" : OverrideSize is not null ? "buffer<override>" : "buffer";

    public override int ComponentCount => 0;

    public override bool IsStorable => true;

    public override bool IsHostShareable => true;

    public override bool HasCreationFixedFootprint => Size is not null;

    public override bool HasFixedFootprint => !IsRuntimeSized;

    public override bool Equals(WgslType? other) => other is WgslBufferType buffer && buffer.Size == Size
        && (ReferenceEquals(buffer.OverrideSize, OverrideSize) || (buffer.OverrideSize is WgslIdentifierExpression { Resolved: { } left } && OverrideSize is WgslIdentifierExpression { Resolved: { } right } && ReferenceEquals(left, right)));

    public override int GetHashCode() => HashCode.Combine(8, Size);
}

/// <summary>
/// A swizzle view type: components of a vector in memory, read and written as a vector of <paramref name="size"/> components
/// (https://gpuweb.github.io/gpuweb/wgsl/#swizzle-view-types).
/// </summary>
internal sealed class WgslSwizzleViewType(WgslAddressSpace addressSpace, WgslVectorType vector, int size) : WgslType
{
    public WgslAddressSpace AddressSpace { get; } = addressSpace;

    /// <summary>The type of the vector in memory.</summary>
    public WgslVectorType Vector { get; } = vector;

    /// <summary>The type of the value read or written through the view.</summary>
    public WgslVectorType ValueType { get; } = new(size, vector.Element);

    public override string Name => $"swizzle<{WgslNames.Format(AddressSpace)}, {Vector.Element.Name}, {Vector.Size}, {ValueType.Size}>";

    public override int ComponentCount => 2;

    public override bool Equals(WgslType? other) => other is WgslSwizzleViewType view && view.AddressSpace == AddressSpace && view.Vector.Equals(Vector) && view.ValueType.Equals(ValueType);

    public override int GetHashCode() => HashCode.Combine(7, AddressSpace, Vector, ValueType);
}

/// <summary>A reference type: the type of a memory view (https://gpuweb.github.io/gpuweb/wgsl/#ref-ptr-types).</summary>
internal sealed class WgslReferenceType(WgslAddressSpace addressSpace, WgslType storeType, WgslAccessMode accessMode) : WgslType
{
    public WgslAddressSpace AddressSpace { get; } = addressSpace;

    public WgslType StoreType { get; } = storeType;

    public WgslAccessMode AccessMode { get; } = accessMode;

    public override string Name => $"ref<{WgslNames.Format(AddressSpace)}, {StoreType.Name}, {WgslNames.Format(AccessMode)}>";

    public override int ComponentCount => WgslPointerType.GetComponentCount(StoreType);

    public override bool Equals(WgslType? other) => other is WgslReferenceType reference && reference.AddressSpace == AddressSpace && reference.StoreType.Equals(StoreType) && reference.AccessMode == AccessMode;

    public override int GetHashCode() => HashCode.Combine(6, AddressSpace, StoreType, AccessMode);
}

internal sealed class WgslSamplerType(bool comparison) : WgslType
{
    public static readonly WgslSamplerType Sampler = new(comparison: false);
    public static readonly WgslSamplerType Comparison = new(comparison: true);

    public bool IsComparison { get; } = comparison;

    public override string Name => IsComparison ? "sampler_comparison" : "sampler";

    public override int ComponentCount => 1;

    public override bool Equals(WgslType? other) => other is WgslSamplerType sampler && sampler.IsComparison == IsComparison;

    public override int GetHashCode() => IsComparison ? 71 : 70;
}

/// <summary>The kinds of the texture types (https://gpuweb.github.io/gpuweb/wgsl/#texture-and-sampler-types).</summary>
internal enum WgslTextureKind : byte
{
    Sampled,
    Multisampled,
    Depth,
    DepthMultisampled,
    Storage,
    External,
}

/// <summary>The dimensions of the texture types.</summary>
internal enum WgslTextureDimension : byte
{
    D1,
    D2,
    D2Array,
    D3,
    Cube,
    CubeArray,
}

internal sealed class WgslTextureType : WgslType
{
    public WgslTextureType(WgslTextureKind kind, WgslTextureDimension dimension, WgslScalarType? sampledType = null, string? texelFormat = null, WgslAccessMode access = WgslAccessMode.Read)
    {
        Kind = kind;
        Dimension = dimension;
        SampledType = sampledType;
        TexelFormat = texelFormat;
        Access = access;
    }

    public WgslTextureKind Kind { get; }

    public WgslTextureDimension Dimension { get; }

    /// <summary>The sampled type of a sampled or multisampled texture (f32, i32 or u32).</summary>
    public WgslScalarType? SampledType { get; }

    /// <summary>The texel format of a storage texture.</summary>
    public string? TexelFormat { get; }

    public WgslAccessMode Access { get; }

    public bool IsArrayed => Dimension is WgslTextureDimension.D2Array or WgslTextureDimension.CubeArray;

    /// <summary>The number of coordinates of the texture (without the array index).</summary>
    public int CoordinateCount => Dimension switch
    {
        WgslTextureDimension.D1 => 1,
        WgslTextureDimension.D2 or WgslTextureDimension.D2Array => 2,
        _ => 3,
    };

    public override string Name => Kind switch
    {
        WgslTextureKind.Sampled => $"texture_{WgslNames.Format(Dimension)}<{SampledType!.Name}>",
        WgslTextureKind.Multisampled => $"texture_multisampled_2d<{SampledType!.Name}>",
        WgslTextureKind.Depth => $"texture_depth_{WgslNames.Format(Dimension)}",
        WgslTextureKind.DepthMultisampled => "texture_depth_multisampled_2d",
        WgslTextureKind.Storage => $"texture_storage_{WgslNames.Format(Dimension)}<{TexelFormat}, {WgslNames.Format(Access)}>",
        _ => "texture_external",
    };

    public override int ComponentCount => 1;

    public override bool Equals(WgslType? other) => other is WgslTextureType texture && texture.Kind == Kind && texture.Dimension == Dimension
        && texture.SampledType == SampledType && texture.TexelFormat == TexelFormat && texture.Access == Access;

    public override int GetHashCode() => HashCode.Combine(7, Kind, Dimension, SampledType, TexelFormat, Access);
}

/// <summary>The interpolation of a user-defined input or output (https://gpuweb.github.io/gpuweb/wgsl/#interpolation).</summary>
internal sealed record WgslInterpolation(string Type, string? Sampling);

/// <summary>The names of the enumerations of WGSL.</summary>
internal static class WgslNames
{
    public static readonly string[] TexelFormats =
    [
        "rgba8unorm", "rgba8snorm", "rgba8uint", "rgba8sint", "rgba16uint", "rgba16sint", "rgba16float", "r32uint", "r32sint", "r32float",
        "rg32uint", "rg32sint", "rg32float", "rgba32uint", "rgba32sint", "rgba32float", "bgra8unorm",

        // texture_formats_tier1 (https://gpuweb.github.io/gpuweb/wgsl/#language_extension-texture_formats_tier1)
        "r8unorm", "r8snorm", "r8uint", "r8sint", "rg8unorm", "rg8snorm", "rg8uint", "rg8sint", "r16unorm", "r16snorm", "r16uint", "r16sint",
        "r16float", "rg16unorm", "rg16snorm", "rg16uint", "rg16sint", "rg16float", "rgba16unorm", "rgba16snorm", "rgb10a2uint", "rgb10a2unorm",
        "rg11b10ufloat",
    ];

    public static string Format(WgslAddressSpace addressSpace) => addressSpace switch
    {
        WgslAddressSpace.Function => "function",
        WgslAddressSpace.Private => "private",
        WgslAddressSpace.Workgroup => "workgroup",
        WgslAddressSpace.Uniform => "uniform",
        WgslAddressSpace.Storage => "storage",
        WgslAddressSpace.Immediate => "immediate",
        _ => "handle",
    };

    public static string Format(WgslAccessMode accessMode) => accessMode switch
    {
        WgslAccessMode.Read => "read",
        WgslAccessMode.Write => "write",
        _ => "read_write",
    };

    public static string Format(WgslTextureDimension dimension) => dimension switch
    {
        WgslTextureDimension.D1 => "1d",
        WgslTextureDimension.D2 => "2d",
        WgslTextureDimension.D2Array => "2d_array",
        WgslTextureDimension.D3 => "3d",
        WgslTextureDimension.Cube => "cube",
        _ => "cube_array",
    };

    public static WgslAddressSpace? ParseAddressSpace(string name) => name switch
    {
        "function" => WgslAddressSpace.Function,
        "private" => WgslAddressSpace.Private,
        "workgroup" => WgslAddressSpace.Workgroup,
        "uniform" => WgslAddressSpace.Uniform,
        "storage" => WgslAddressSpace.Storage,
        "immediate" => WgslAddressSpace.Immediate,
        _ => null,
    };

    public static WgslAccessMode? ParseAccessMode(string name) => name switch
    {
        "read" => WgslAccessMode.Read,
        "write" => WgslAccessMode.Write,
        "read_write" => WgslAccessMode.ReadWrite,
        _ => null,
    };

    /// <summary>The channel type of a texel format (f32, i32 or u32).</summary>
    public static WgslScalarType GetTexelChannelType(string format) => format switch
    {
        _ when format.EndsWith("uint", StringComparison.Ordinal) => WgslScalarType.U32,
        _ when format.EndsWith("sint", StringComparison.Ordinal) => WgslScalarType.I32,
        _ => WgslScalarType.F32,
    };

    /// <summary>Formats a type list for the messages.</summary>
    public static string FormatTypes(IEnumerable<WgslType> types)
    {
        var sb = new StringBuilder();
        foreach (var type in types)
        {
            if (sb.Length > 0)
            {
                sb.Append(", ");
            }

            sb.Append(type.Name);
        }

        return sb.ToString();
    }
}
