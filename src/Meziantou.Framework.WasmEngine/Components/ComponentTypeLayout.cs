using Meziantou.Framework.WasmEngine.Components.Binary;
using Meziantou.Framework.WasmEngine.Components.Runtime;

namespace Meziantou.Framework.WasmEngine.Components;

/// <summary>
/// How the values of a type are stored in the memory (canonical ABI "alignment" and "elem_size") and passed as core values
/// (canonical ABI "flatten_type"). It is computed once by type, from the layouts of the types that the type refers to.
/// </summary>
internal sealed class ComponentTypeLayout
{
    /// <summary>The value of <see cref="FlatCount"/> for the types that have too many core values to be passed without the memory.</summary>
    public const int TooManyFlatValues = CanonicalAbi.MaxFlatParams + 1;

    /// <summary>The sizes are saturated: a larger value cannot be in a memory, and the computations on the sizes do not overflow.</summary>
    private const ulong MaxSize = 1UL << 32;

    private ComponentTypeLayout(ulong alignment, ulong size, CoreValKind[]? flatTypes)
    {
        Alignment = alignment;
        Size = size;
        FlatTypes = flatTypes ?? [];
        FlatCount = flatTypes is null ? TooManyFlatValues : flatTypes.Length;
    }

    public ulong Alignment { get; }

    public ulong Size { get; }

    /// <summary>The offsets of the fields of a record.</summary>
    public ulong[] FieldOffsets { get; private init; } = [];

    /// <summary>The size of the discriminant of a variant.</summary>
    public int DiscriminantSize { get; private init; }

    /// <summary>The offset of the payload of a variant.</summary>
    public ulong PayloadOffset { get; private init; }

    /// <summary>The number of core values, or <see cref="TooManyFlatValues"/>.</summary>
    public int FlatCount { get; }

    /// <summary>The core values, empty when they are too many. The array must not be modified.</summary>
    public CoreValKind[] FlatTypes { get; }

    /// <summary>Computes the layout of a type. The types are not nested deeply (see <see cref="ComponentType.MaxDepth"/>).</summary>
    public static ComponentTypeLayout Create(ComponentValueType type, ComponentTypeLayouts layouts)
    {
        type = type.Despecialized;
        switch (type)
        {
            case ComponentListType { FixedLength: { } length } list:
                return CreateFixedLengthList(layouts.Get(list.ElementType), (ulong)length);

            case ComponentRecordType record:
                return CreateRecord(record, layouts);

            case ComponentVariantType variant:
                return CreateVariant(variant, layouts);

            case ComponentFlagsType flags:
                var flagsSize = flags.Labels.Length <= 8 ? 1UL : flags.Labels.Length <= 16 ? 2UL : 4UL;
                return new ComponentTypeLayout(flagsSize, flagsSize, [CoreValKind.I32]);

            case ComponentBorrowType borrow when layouts.PassesRepresentation(borrow.Resource):
                return borrow.Resource.Is64 ? new ComponentTypeLayout(8, 8, [CoreValKind.I64]) : new ComponentTypeLayout(4, 4, [CoreValKind.I32]);
        }

        switch (type.Kind)
        {
            case ComponentValueTypeKind.Bool or ComponentValueTypeKind.S8 or ComponentValueTypeKind.U8:
                return new ComponentTypeLayout(1, 1, [CoreValKind.I32]);
            case ComponentValueTypeKind.S16 or ComponentValueTypeKind.U16:
                return new ComponentTypeLayout(2, 2, [CoreValKind.I32]);
            case ComponentValueTypeKind.S64 or ComponentValueTypeKind.U64:
                return new ComponentTypeLayout(8, 8, [CoreValKind.I64]);
            case ComponentValueTypeKind.F32:
                return new ComponentTypeLayout(4, 4, [CoreValKind.F32]);
            case ComponentValueTypeKind.F64:
                return new ComponentTypeLayout(8, 8, [CoreValKind.F64]);
            case ComponentValueTypeKind.String or ComponentValueTypeKind.List:
                // A pointer and a length
                return layouts.Is64 ? new ComponentTypeLayout(8, 16, [CoreValKind.I64, CoreValKind.I64]) : new ComponentTypeLayout(4, 8, [CoreValKind.I32, CoreValKind.I32]);
            default:
                // A number of 32 bits, a char or the index of a handle
                return new ComponentTypeLayout(4, 4, [CoreValKind.I32]);
        }
    }

    private static ComponentTypeLayout CreateFixedLengthList(ComponentTypeLayout element, ulong length)
    {
        CoreValKind[]? flatTypes = null;
        if ((ulong)element.FlatCount * length < TooManyFlatValues)
        {
            flatTypes = new CoreValKind[element.FlatCount * (int)length];
            for (var i = 0; i < flatTypes.Length; i++)
            {
                flatTypes[i] = element.FlatTypes[i % element.FlatCount];
            }
        }

        // The length is less than 2^31 and the size of the element is at most 2^32
        return new ComponentTypeLayout(element.Alignment, Math.Min(element.Size * length, MaxSize), flatTypes);
    }

    private static ComponentTypeLayout CreateRecord(ComponentRecordType record, ComponentTypeLayouts layouts)
    {
        ulong alignment = 1;
        ulong size = 0;
        List<CoreValKind>? flatTypes = [];
        var offsets = new ulong[record.Fields.Length];
        for (var i = 0; i < offsets.Length; i++)
        {
            var field = layouts.Get(record.Fields[i].Type);
            offsets[i] = CanonicalAbi.AlignTo(size, field.Alignment);
            size = Math.Min(offsets[i] + field.Size, MaxSize);
            alignment = Math.Max(alignment, field.Alignment);
            if (flatTypes is not null)
            {
                if (flatTypes.Count + field.FlatCount < TooManyFlatValues)
                {
                    flatTypes.AddRange(field.FlatTypes);
                }
                else
                {
                    flatTypes = null;
                }
            }
        }

        return new ComponentTypeLayout(alignment, CanonicalAbi.AlignTo(size, alignment), flatTypes?.ToArray()) { FieldOffsets = offsets };
    }

    private static ComponentTypeLayout CreateVariant(ComponentVariantType variant, ComponentTypeLayouts layouts)
    {
        // The core values of a variant are the discriminant, then values that can contain the core values of each case
        Span<CoreValKind> flatTypes = stackalloc CoreValKind[TooManyFlatValues];
        flatTypes[0] = CoreValKind.I32;
        var flatCount = 1;
        ulong caseAlignment = 1;
        ulong caseSize = 0;
        foreach (var @case in variant.Cases)
        {
            if (@case.Type is not { } caseType)
                continue;

            var payload = layouts.Get(caseType);
            caseAlignment = Math.Max(caseAlignment, payload.Alignment);
            caseSize = Math.Max(caseSize, payload.Size);
            if (flatCount >= TooManyFlatValues || payload.FlatCount + 1 >= TooManyFlatValues)
            {
                flatCount = TooManyFlatValues;
                continue;
            }

            for (var i = 0; i < payload.FlatTypes.Length; i++)
            {
                flatTypes[i + 1] = i + 1 < flatCount ? Join(flatTypes[i + 1], payload.FlatTypes[i]) : payload.FlatTypes[i];
            }

            flatCount = Math.Max(flatCount, payload.FlatCount + 1);
        }

        var discriminantSize = GetDiscriminantSize(variant.Cases.Length);
        var alignment = Math.Max((ulong)discriminantSize, caseAlignment);
        var payloadOffset = CanonicalAbi.AlignTo((ulong)discriminantSize, caseAlignment);
        return new ComponentTypeLayout(alignment, CanonicalAbi.AlignTo(Math.Min(payloadOffset + caseSize, MaxSize), alignment), flatCount < TooManyFlatValues ? flatTypes[..flatCount].ToArray() : null)
        {
            DiscriminantSize = discriminantSize,
            PayloadOffset = payloadOffset,
        };
    }

    /// <summary>The size of the discriminant of a variant (canonical ABI "discriminant_type").</summary>
    private static int GetDiscriminantSize(int caseCount) => caseCount <= 256 ? 1 : caseCount <= 65536 ? 2 : 4;

    /// <summary>The type of a core value that can contain a value of either type (canonical ABI "join").</summary>
    private static CoreValKind Join(CoreValKind a, CoreValKind b)
    {
        if (a == b)
            return a;

        if ((a == CoreValKind.I32 && b == CoreValKind.F32) || (a == CoreValKind.F32 && b == CoreValKind.I32))
            return CoreValKind.I32;

        return CoreValKind.I64;
    }
}

/// <summary>
/// The layouts of the types in a context: the pointers are <c>i32</c> or <c>i64</c>, and an instance receives the
/// representation of the borrowed resources that it implements instead of a handle. The types keep the layouts that do not
/// depend on the instance.
/// </summary>
/// <param name="is64">Whether the pointers are <c>i64</c>.</param>
/// <param name="passesRepresentation">Whether the representation of a resource type is passed instead of a handle, or null when it never is.</param>
internal sealed class ComponentTypeLayouts(bool is64, Func<ComponentResourceType, bool>? passesRepresentation)
{
    private Dictionary<ComponentValueType, ComponentTypeLayout>? _layouts;

    public static ComponentTypeLayouts Memory32 { get; } = new(is64: false, passesRepresentation: null);

    public static ComponentTypeLayouts Memory64 { get; } = new(is64: true, passesRepresentation: null);

    public bool Is64 => is64;

    public bool PassesRepresentation(ComponentResourceType resource) => passesRepresentation is not null && passesRepresentation(resource);

    public ComponentTypeLayout Get(ComponentValueType type)
    {
        // The representations that are an i32 have the layout of a handle
        if (passesRepresentation is null || !type.Features.HasFlag(ComponentTypeFeatures.WideBorrow))
            return type.GetLayout(is64);

        _layouts ??= new Dictionary<ComponentValueType, ComponentTypeLayout>(ReferenceEqualityComparer.Instance);
        if (!_layouts.TryGetValue(type, out var layout))
        {
            layout = ComponentTypeLayout.Create(type, this);
            _layouts.Add(type, layout);
        }

        return layout;
    }
}
