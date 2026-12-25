using System.Collections.Immutable;
using System.Diagnostics.CodeAnalysis;
using System.Text;

namespace Meziantou.Framework.WasmEngine.Components;

#pragma warning disable CA1720 // The names are the names of the value types of the component model (char, string)

/// <summary>The kinds of the value types of the component model.</summary>
public enum ComponentValueTypeKind
{
    /// <summary><c>bool</c>.</summary>
    Bool,

    /// <summary><c>s8</c>.</summary>
    S8,

    /// <summary><c>u8</c>.</summary>
    U8,

    /// <summary><c>s16</c>.</summary>
    S16,

    /// <summary><c>u16</c>.</summary>
    U16,

    /// <summary><c>s32</c>.</summary>
    S32,

    /// <summary><c>u32</c>.</summary>
    U32,

    /// <summary><c>s64</c>.</summary>
    S64,

    /// <summary><c>u64</c>.</summary>
    U64,

    /// <summary><c>f32</c>.</summary>
    F32,

    /// <summary><c>f64</c>.</summary>
    F64,

    /// <summary><c>char</c>: a Unicode scalar value.</summary>
    Char,

    /// <summary><c>string</c>.</summary>
    String,

    /// <summary><c>error-context</c>.</summary>
    ErrorContext,

    /// <summary><c>list</c>.</summary>
    List,

    /// <summary><c>record</c>.</summary>
    Record,

    /// <summary><c>tuple</c>.</summary>
    Tuple,

    /// <summary><c>variant</c>.</summary>
    Variant,

    /// <summary><c>enum</c>.</summary>
    Enum,

    /// <summary><c>option</c>.</summary>
    Option,

    /// <summary><c>result</c>.</summary>
    Result,

    /// <summary><c>flags</c>.</summary>
    Flags,

    /// <summary><c>own</c>: an owned handle to a resource.</summary>
    Own,

    /// <summary><c>borrow</c>: a borrowed handle to a resource.</summary>
    Borrow,

    /// <summary><c>stream</c>.</summary>
    Stream,

    /// <summary><c>future</c>.</summary>
    Future,

    /// <summary><c>map</c>.</summary>
    Map,
}

/// <summary>A type of the component model: a value type, a function type, a resource type, a component type or an instance type.</summary>
public abstract class ComponentType
{
    /// <summary>The maximum nesting of the value types, and of the component types and the instance types.</summary>
    internal const int MaxDepth = 100;

    /// <summary>The maximum size of a type (see <see cref="Size"/>).</summary>
    internal const int MaxSize = 1_000_000;

    /// <summary>The length after which the text of a type is truncated: a type that refers to large types has a huge text.</summary>
    private const int MaxTextLength = 64 * 1024;

    private protected ComponentType()
    {
    }

    /// <summary>
    /// The nesting of the type: of the value types for a value type or a function type, of the component types and the
    /// instance types for the others.
    /// </summary>
    internal int Depth { get; private protected set; } = 1;

    /// <summary>
    /// The number of nodes of the type (types, fields, cases, labels, exports), where a type that is used several times
    /// counts each time: a few types that refer to each other several times describe a huge type.
    /// </summary>
    internal int Size { get; private protected set; } = 1;

    /// <summary>What the type and the types that it refers to contain.</summary>
    internal ComponentTypeFeatures Features { get; private protected set; }

    /// <summary>Whether the type exceeds <see cref="MaxDepth"/> or <see cref="MaxSize"/>.</summary>
    internal bool ExceedsLimits => Depth > MaxDepth || Size > MaxSize;

    private protected void AddSize(int size) => Size = (int)Math.Min((long)Size + size, int.MaxValue);

    private protected string GetText()
    {
        var builder = new StringBuilder();
        Write(builder);
        return builder.ToString();
    }

    /// <summary>Writes the type in the text format.</summary>
    internal abstract void Write(StringBuilder builder);

    /// <summary>Writes a type that another type refers to, unless the text is already too long.</summary>
    internal void WriteNested(StringBuilder builder)
    {
        if (builder.Length > MaxTextLength)
        {
            builder.Append("...");
        }
        else
        {
            Write(builder);
        }
    }
}

/// <summary>What a type and the types that it refers to contain.</summary>
[Flags]
internal enum ComponentTypeFeatures
{
    None = 0,

    /// <summary>A <c>borrow</c> handle, including in the elements of the streams and the futures.</summary>
    Borrow = 1,

    /// <summary>An <c>own</c> handle, including in the elements of the streams and the futures.</summary>
    Own = 1 << 1,

    /// <summary>A <c>stream</c> or a <c>future</c>.</summary>
    AsyncValue = 1 << 2,

    /// <summary>The import or the export of a resource type.</summary>
    Resource = 1 << 3,

    /// <summary>A type that an import or an export can name: a <c>record</c>, a <c>variant</c>, an <c>enum</c> or a <c>flags</c> type.</summary>
    Named = 1 << 4,

    /// <summary>A value stored in the memory: a <c>string</c>, a <c>list</c> without fixed length or a <c>map</c>. The elements of the streams and the futures are not part of the value.</summary>
    Pointer = 1 << 5,

    /// <summary>A <c>borrow</c> of a resource whose representation is an <c>i64</c>, stored in the value: the layout of the type depends on the instance that receives it.</summary>
    WideBorrow = 1 << 6,

    /// <summary>A handle to a resource, or a resource type.</summary>
    AnyResource = Borrow | Own | Resource,
}

/// <summary>
/// A value type of the component model. The value types are structural: two value types are equal when they have the
/// same structure, except the handles, whose resource types are compared by identity.
/// </summary>
/// <remarks>
/// The types are nested up to 100 levels, and a type has at most 1,000,000 nodes (types, fields, cases and labels, where a
/// type that is used several times counts each time). The constructors throw an <see cref="ArgumentException"/> for a type
/// that exceeds these limits.
/// </remarks>
public abstract class ComponentValueType : ComponentType, IEquatable<ComponentValueType>
{
    private ComponentValueType? _despecialized;
    private ComponentTypeLayout? _layout32;
    private ComponentTypeLayout? _layout64;
    private int _hashCode;

    private protected ComponentValueType(ComponentValueTypeKind kind)
    {
        Kind = kind;
    }

    /// <summary>
    /// The type without the shorthands (canonical ABI "despecialize"): a tuple is a record, an enum, an option and a result
    /// are variants, and a map is a list of records.
    /// </summary>
    internal ComponentValueType Despecialized => _despecialized ??= Despecialize();

    private protected virtual ComponentValueType Despecialize() => this;

    /// <summary>The layout of the values of the type, for a memory whose addresses are <c>i64</c> or <c>i32</c>. The borrowed handles are indices (see <see cref="ComponentTypeLayouts"/>).</summary>
    internal ComponentTypeLayout GetLayout(bool is64) => is64
        ? _layout64 ??= ComponentTypeLayout.Create(this, ComponentTypeLayouts.Memory64)
        : _layout32 ??= ComponentTypeLayout.Create(this, ComponentTypeLayouts.Memory32);

    /// <summary>Adds a type that the type refers to (a type without value, such as a case without payload, is null).</summary>
    /// <param name="type">The type.</param>
    /// <param name="excludedFeatures">The features that the type does not get from the other type.</param>
    private protected void AddType(ComponentValueType? type, ComponentTypeFeatures excludedFeatures = ComponentTypeFeatures.None)
    {
        AddSize(type is null ? 1 : type.Size);
        if (type is not null)
        {
            Depth = Math.Max(Depth, type.Depth + 1);
            Features |= type.Features & ~excludedFeatures;
        }
    }

    private protected void CheckLimits(string parameterName)
    {
        if (Depth > MaxDepth)
            throw new ArgumentException("The types are nested too deeply", parameterName);

        if (Size > MaxSize)
            throw new ArgumentException("The type is too large", parameterName);
    }

    /// <summary>Gets the kind of the type.</summary>
    public ComponentValueTypeKind Kind { get; }

    /// <summary>The <c>bool</c> type.</summary>
    public static ComponentPrimitiveType Bool { get; } = new(ComponentValueTypeKind.Bool);

    /// <summary>The <c>s8</c> type.</summary>
    public static ComponentPrimitiveType S8 { get; } = new(ComponentValueTypeKind.S8);

    /// <summary>The <c>u8</c> type.</summary>
    public static ComponentPrimitiveType U8 { get; } = new(ComponentValueTypeKind.U8);

    /// <summary>The <c>s16</c> type.</summary>
    public static ComponentPrimitiveType S16 { get; } = new(ComponentValueTypeKind.S16);

    /// <summary>The <c>u16</c> type.</summary>
    public static ComponentPrimitiveType U16 { get; } = new(ComponentValueTypeKind.U16);

    /// <summary>The <c>s32</c> type.</summary>
    public static ComponentPrimitiveType S32 { get; } = new(ComponentValueTypeKind.S32);

    /// <summary>The <c>u32</c> type.</summary>
    public static ComponentPrimitiveType U32 { get; } = new(ComponentValueTypeKind.U32);

    /// <summary>The <c>s64</c> type.</summary>
    public static ComponentPrimitiveType S64 { get; } = new(ComponentValueTypeKind.S64);

    /// <summary>The <c>u64</c> type.</summary>
    public static ComponentPrimitiveType U64 { get; } = new(ComponentValueTypeKind.U64);

    /// <summary>The <c>f32</c> type.</summary>
    public static ComponentPrimitiveType F32 { get; } = new(ComponentValueTypeKind.F32);

    /// <summary>The <c>f64</c> type.</summary>
    public static ComponentPrimitiveType F64 { get; } = new(ComponentValueTypeKind.F64);

    /// <summary>The <c>char</c> type.</summary>
    public static ComponentPrimitiveType Char { get; } = new(ComponentValueTypeKind.Char);

    /// <summary>The <c>string</c> type.</summary>
    public static ComponentPrimitiveType String { get; } = new(ComponentValueTypeKind.String);

    /// <summary>The <c>error-context</c> type.</summary>
    public static ComponentPrimitiveType ErrorContext { get; } = new(ComponentValueTypeKind.ErrorContext);

    /// <inheritdoc/>
    public abstract bool Equals([NotNullWhen(true)] ComponentValueType? other);

    /// <inheritdoc/>
    public sealed override bool Equals([NotNullWhen(true)] object? obj) => obj is ComponentValueType other && Equals(other);

    /// <inheritdoc/>
    public abstract override int GetHashCode();

    /// <summary>Returns the type in the text format, such as <c>(list u8)</c>. The text of a very large type is truncated.</summary>
    public sealed override string ToString() => GetText();

    /// <summary>The hash code, computed once: a type can refer to the same type several times, at each level.</summary>
    private protected int CachedHashCode
    {
        get
        {
            if (_hashCode == 0)
            {
                var hashCode = ComputeHashCode();
                _hashCode = hashCode == 0 ? 1 : hashCode;
            }

            return _hashCode;
        }
    }

    private protected abstract int ComputeHashCode();

    /// <summary>Whether two types are equal. The sizes and the hash codes are compared first: they are computed once.</summary>
    internal static bool AreEqual(ComponentValueType? left, ComponentValueType? right)
    {
        if (ReferenceEquals(left, right))
            return true;

        return left is not null && right is not null && left.Kind == right.Kind && left.Size == right.Size && left.CachedHashCode == right.CachedHashCode && left.Equals(right);
    }
}

/// <summary>A primitive value type: a number, <c>bool</c>, <c>char</c>, <c>string</c> or <c>error-context</c>.</summary>
public sealed class ComponentPrimitiveType : ComponentValueType
{
    internal ComponentPrimitiveType(ComponentValueTypeKind kind)
        : base(kind)
    {
        Features = kind == ComponentValueTypeKind.String ? ComponentTypeFeatures.Pointer : ComponentTypeFeatures.None;
    }

    /// <inheritdoc/>
    public override bool Equals(ComponentValueType? other) => other is ComponentPrimitiveType primitive && primitive.Kind == Kind;

    /// <inheritdoc/>
    public override int GetHashCode() => CachedHashCode;

    private protected override int ComputeHashCode() => (int)Kind + 1;

    internal override void Write(StringBuilder builder) => builder.Append(Kind switch
    {
        ComponentValueTypeKind.ErrorContext => "error-context",
        _ => Kind.ToString().ToLowerInvariant(),
    });
}

/// <summary>A <c>list</c> type: a sequence of values of an element type, of a fixed length or not.</summary>
public sealed class ComponentListType : ComponentValueType
{
    /// <summary>Initializes a new instance of the <see cref="ComponentListType"/> class.</summary>
    /// <param name="elementType">The type of the elements.</param>
    /// <param name="fixedLength">The length of a fixed-length list, or null.</param>
    /// <exception cref="ArgumentException">The type is too large, or its types are nested too deeply.</exception>
    public ComponentListType(ComponentValueType elementType, int? fixedLength = null)
        : base(ComponentValueTypeKind.List)
    {
        ArgumentNullException.ThrowIfNull(elementType);
        if (fixedLength is <= 0)
            throw new ArgumentOutOfRangeException(nameof(fixedLength), "The length of a fixed-length list must be positive");

        ElementType = elementType;
        FixedLength = fixedLength;
        Initialize();
        CheckLimits(nameof(elementType));
    }

    /// <summary>Creates the list that a map is a shorthand of.</summary>
    internal ComponentListType(ComponentRecordType entryType)
        : base(ComponentValueTypeKind.List)
    {
        ElementType = entryType;
        Initialize();
    }

    private void Initialize()
    {
        // The elements of a list without fixed length are not in the value
        AddType(ElementType, FixedLength is null ? ComponentTypeFeatures.WideBorrow : ComponentTypeFeatures.None);
        if (FixedLength is null)
        {
            Features |= ComponentTypeFeatures.Pointer;
        }
    }

    /// <summary>Gets the type of the elements.</summary>
    public ComponentValueType ElementType { get; }

    /// <summary>Gets the length of a fixed-length list, or null.</summary>
    public int? FixedLength { get; }

    /// <inheritdoc/>
    public override bool Equals(ComponentValueType? other) => other is ComponentListType list && list.FixedLength == FixedLength && AreEqual(list.ElementType, ElementType);

    /// <inheritdoc/>
    public override int GetHashCode() => CachedHashCode;

    private protected override int ComputeHashCode() => HashCode.Combine(Kind, ElementType, FixedLength);

    internal override void Write(StringBuilder builder)
    {
        builder.Append("(list ");
        ElementType.WriteNested(builder);
        if (FixedLength is { } length)
        {
            builder.Append(' ').Append(length.ToString(System.Globalization.CultureInfo.InvariantCulture));
        }

        builder.Append(')');
    }
}

/// <summary>A field of a <see cref="ComponentRecordType"/>, or a parameter of a <see cref="ComponentFunctionType"/>.</summary>
/// <param name="Name">The name of the field.</param>
/// <param name="Type">The type of the field.</param>
public readonly record struct ComponentField(string Name, ComponentValueType Type);

/// <summary>A case of a <see cref="ComponentVariantType"/>.</summary>
/// <param name="Name">The name of the case.</param>
/// <param name="Type">The type of the payload of the case, or null.</param>
public readonly record struct ComponentCase(string Name, ComponentValueType? Type);

/// <summary>A <c>record</c> type: named fields.</summary>
public sealed class ComponentRecordType : ComponentValueType
{
    /// <summary>Initializes a new instance of the <see cref="ComponentRecordType"/> class.</summary>
    /// <param name="fields">The fields, at least one.</param>
    /// <exception cref="ArgumentException">There is no field, the type is too large, or its types are nested too deeply.</exception>
    public ComponentRecordType(IEnumerable<ComponentField> fields)
        : base(ComponentValueTypeKind.Record)
    {
        ArgumentNullException.ThrowIfNull(fields);
        Fields = [.. fields];
        if (Fields.Length == 0)
            throw new ArgumentException("A record has at least one field", nameof(fields));

        Initialize();
        CheckLimits(nameof(fields));
    }

    /// <summary>Creates the record that a tuple is a shorthand of.</summary>
    internal ComponentRecordType(ComponentTupleType tuple)
        : base(ComponentValueTypeKind.Record)
    {
        Fields = [.. tuple.Types.Select((type, i) => new ComponentField(i.ToString(System.Globalization.CultureInfo.InvariantCulture), type))];
        Initialize();
    }

    private void Initialize()
    {
        Features = ComponentTypeFeatures.Named;
        foreach (var field in Fields)
        {
            AddType(field.Type);
        }
    }

    /// <summary>Gets the fields.</summary>
    public ImmutableArray<ComponentField> Fields { get; }

    /// <inheritdoc/>
    public override bool Equals(ComponentValueType? other)
    {
        if (other is not ComponentRecordType record || record.Fields.Length != Fields.Length)
            return false;

        for (var i = 0; i < Fields.Length; i++)
        {
            if (!string.Equals(Fields[i].Name, record.Fields[i].Name, StringComparison.Ordinal) || !AreEqual(Fields[i].Type, record.Fields[i].Type))
                return false;
        }

        return true;
    }

    /// <inheritdoc/>
    public override int GetHashCode() => CachedHashCode;

    private protected override int ComputeHashCode()
    {
        var hash = new HashCode();
        hash.Add(Kind);
        foreach (var field in Fields)
        {
            hash.Add(field.Name, StringComparer.Ordinal);
            hash.Add(field.Type);
        }

        return hash.ToHashCode();
    }

    internal override void Write(StringBuilder builder)
    {
        builder.Append("(record");
        foreach (var field in Fields)
        {
            builder.Append(" (field \"").Append(field.Name).Append("\" ");
            field.Type.WriteNested(builder);
            builder.Append(')');
        }

        builder.Append(')');
    }
}

/// <summary>A <c>tuple</c> type: unnamed fields.</summary>
public sealed class ComponentTupleType : ComponentValueType
{
    /// <summary>Initializes a new instance of the <see cref="ComponentTupleType"/> class.</summary>
    /// <param name="types">The types of the fields, at least one.</param>
    /// <exception cref="ArgumentException">There is no field, the type is too large, or its types are nested too deeply.</exception>
    public ComponentTupleType(IEnumerable<ComponentValueType> types)
        : base(ComponentValueTypeKind.Tuple)
    {
        ArgumentNullException.ThrowIfNull(types);
        Types = [.. types];
        if (Types.Length == 0)
            throw new ArgumentException("A tuple has at least one field", nameof(types));

        Initialize();
        CheckLimits(nameof(types));
    }

    /// <summary>Creates the tuple of the parameters or of the results of a function, or of an entry of a map: it is not part of the nesting of the types of the component.</summary>
    internal static ComponentTupleType CreateUnchecked(ImmutableArray<ComponentValueType> types) => new(types, _: false);

    private ComponentTupleType(ImmutableArray<ComponentValueType> types, bool _)
        : base(ComponentValueTypeKind.Tuple)
    {
        Types = types;
        Initialize();
    }

    private void Initialize()
    {
        foreach (var type in Types)
        {
            AddType(type);
        }
    }

    private protected override ComponentValueType Despecialize() => new ComponentRecordType(this);

    /// <summary>Gets the types of the fields.</summary>
    public ImmutableArray<ComponentValueType> Types { get; }

    /// <inheritdoc/>
    public override bool Equals(ComponentValueType? other)
    {
        if (other is not ComponentTupleType tuple || tuple.Types.Length != Types.Length)
            return false;

        for (var i = 0; i < Types.Length; i++)
        {
            if (!AreEqual(Types[i], tuple.Types[i]))
                return false;
        }

        return true;
    }

    /// <inheritdoc/>
    public override int GetHashCode() => CachedHashCode;

    private protected override int ComputeHashCode()
    {
        var hash = new HashCode();
        hash.Add(Kind);
        foreach (var type in Types)
        {
            hash.Add(type);
        }

        return hash.ToHashCode();
    }

    internal override void Write(StringBuilder builder)
    {
        builder.Append("(tuple");
        foreach (var type in Types)
        {
            builder.Append(' ');
            type.WriteNested(builder);
        }

        builder.Append(')');
    }
}

/// <summary>A <c>variant</c> type: one of several named cases, each with an optional payload.</summary>
public sealed class ComponentVariantType : ComponentValueType
{
    private Dictionary<string, int>? _caseIndices;

    /// <summary>Initializes a new instance of the <see cref="ComponentVariantType"/> class.</summary>
    /// <param name="cases">The cases, at least one.</param>
    /// <exception cref="ArgumentException">There is no case, the type is too large, or its types are nested too deeply.</exception>
    public ComponentVariantType(IEnumerable<ComponentCase> cases)
        : base(ComponentValueTypeKind.Variant)
    {
        ArgumentNullException.ThrowIfNull(cases);
        Cases = [.. cases];
        if (Cases.Length == 0)
            throw new ArgumentException("A variant has at least one case", nameof(cases));

        Initialize();
        CheckLimits(nameof(cases));
    }

    /// <summary>Creates the variant that an enum, an option or a result is a shorthand of.</summary>
    internal static ComponentVariantType CreateUnchecked(ImmutableArray<ComponentCase> cases) => new(cases, _: false);

    private ComponentVariantType(ImmutableArray<ComponentCase> cases, bool _)
        : base(ComponentValueTypeKind.Variant)
    {
        Cases = cases;
        Initialize();
    }

    private void Initialize()
    {
        Features = ComponentTypeFeatures.Named;
        foreach (var @case in Cases)
        {
            AddType(@case.Type);
        }
    }

    /// <summary>Returns the index of the first case whose name is <paramref name="name"/>, or -1.</summary>
    internal int GetCaseIndex(string name)
    {
        // A few comparisons are faster than a lookup
        if (Cases.Length <= 8)
        {
            for (var i = 0; i < Cases.Length; i++)
            {
                if (string.Equals(Cases[i].Name, name, StringComparison.Ordinal))
                    return i;
            }

            return -1;
        }

        if (_caseIndices is not { } indices)
        {
            indices = new Dictionary<string, int>(Cases.Length, StringComparer.Ordinal);
            for (var i = 0; i < Cases.Length; i++)
            {
                _ = indices.TryAdd(Cases[i].Name, i);
            }

            _caseIndices = indices;
        }

        return indices.TryGetValue(name, out var index) ? index : -1;
    }

    /// <summary>Gets the cases.</summary>
    public ImmutableArray<ComponentCase> Cases { get; }

    /// <inheritdoc/>
    public override bool Equals(ComponentValueType? other)
    {
        if (other is not ComponentVariantType variant || variant.Cases.Length != Cases.Length)
            return false;

        for (var i = 0; i < Cases.Length; i++)
        {
            if (!string.Equals(Cases[i].Name, variant.Cases[i].Name, StringComparison.Ordinal) || !AreEqual(Cases[i].Type, variant.Cases[i].Type))
                return false;
        }

        return true;
    }

    /// <inheritdoc/>
    public override int GetHashCode() => CachedHashCode;

    private protected override int ComputeHashCode()
    {
        var hash = new HashCode();
        hash.Add(Kind);
        foreach (var @case in Cases)
        {
            hash.Add(@case.Name, StringComparer.Ordinal);
            hash.Add(@case.Type);
        }

        return hash.ToHashCode();
    }

    internal override void Write(StringBuilder builder)
    {
        builder.Append("(variant");
        foreach (var @case in Cases)
        {
            builder.Append(" (case \"").Append(@case.Name).Append('"');
            if (@case.Type is { } type)
            {
                builder.Append(' ');
                type.WriteNested(builder);
            }

            builder.Append(')');
        }

        builder.Append(')');
    }
}

/// <summary>A type whose values are labels: an <c>enum</c> (one label) or <c>flags</c> (a set of labels).</summary>
public abstract class ComponentLabelsType : ComponentValueType
{
    private protected ComponentLabelsType(ComponentValueTypeKind kind, IEnumerable<string> labels)
        : base(kind)
    {
        ArgumentNullException.ThrowIfNull(labels);
        Labels = [.. labels];
        if (Labels.Length == 0)
            throw new ArgumentException("The type has at least one label", nameof(labels));

        Features = ComponentTypeFeatures.Named;
        AddSize(Labels.Length);
        CheckLimits(nameof(labels));
    }

    /// <summary>Gets the labels.</summary>
    public ImmutableArray<string> Labels { get; }

    /// <inheritdoc/>
    public override bool Equals(ComponentValueType? other) => other is ComponentLabelsType labels && labels.Kind == Kind && labels.Labels.AsSpan().SequenceEqual(Labels.AsSpan(), StringComparer.Ordinal);

    /// <inheritdoc/>
    public override int GetHashCode() => CachedHashCode;

    private protected override int ComputeHashCode()
    {
        var hash = new HashCode();
        hash.Add(Kind);
        foreach (var label in Labels)
        {
            hash.Add(label, StringComparer.Ordinal);
        }

        return hash.ToHashCode();
    }

    internal override void Write(StringBuilder builder)
    {
        builder.Append(Kind == ComponentValueTypeKind.Enum ? "(enum" : "(flags");
        foreach (var label in Labels)
        {
            builder.Append(" \"").Append(label).Append('"');
        }

        builder.Append(')');
    }
}

/// <summary>An <c>enum</c> type: one of several labels.</summary>
public sealed class ComponentEnumType : ComponentLabelsType
{
    /// <summary>Initializes a new instance of the <see cref="ComponentEnumType"/> class.</summary>
    /// <param name="labels">The labels, at least one.</param>
    /// <exception cref="ArgumentException">There is no label, or too many labels.</exception>
    public ComponentEnumType(IEnumerable<string> labels)
        : base(ComponentValueTypeKind.Enum, labels)
    {
    }

    private protected override ComponentValueType Despecialize() => ComponentVariantType.CreateUnchecked([.. Labels.Select(label => new ComponentCase(label, Type: null))]);
}

/// <summary>A <c>flags</c> type: a set of labels (1 to 32 labels).</summary>
public sealed class ComponentFlagsType : ComponentLabelsType
{
    /// <summary>Initializes a new instance of the <see cref="ComponentFlagsType"/> class.</summary>
    /// <param name="labels">The labels, 1 to 32.</param>
    public ComponentFlagsType(IEnumerable<string> labels)
        : base(ComponentValueTypeKind.Flags, labels)
    {
        if (Labels.Length > 32)
            throw new ArgumentException("A flags type has at most 32 labels", nameof(labels));
    }
}

/// <summary>An <c>option</c> type: a value of a type, or none.</summary>
public sealed class ComponentOptionType : ComponentValueType
{
    /// <summary>Initializes a new instance of the <see cref="ComponentOptionType"/> class.</summary>
    /// <param name="type">The type of the value.</param>
    /// <exception cref="ArgumentException">The type is too large, or its types are nested too deeply.</exception>
    public ComponentOptionType(ComponentValueType type)
        : base(ComponentValueTypeKind.Option)
    {
        ArgumentNullException.ThrowIfNull(type);
        Type = type;
        AddType(type);
        CheckLimits(nameof(type));
    }

    private protected override ComponentValueType Despecialize() => ComponentVariantType.CreateUnchecked([new("none", null), new("some", Type)]);

    /// <summary>Gets the type of the value.</summary>
    public ComponentValueType Type { get; }

    /// <inheritdoc/>
    public override bool Equals(ComponentValueType? other) => other is ComponentOptionType option && AreEqual(option.Type, Type);

    /// <inheritdoc/>
    public override int GetHashCode() => CachedHashCode;

    private protected override int ComputeHashCode() => HashCode.Combine(Kind, Type);

    internal override void Write(StringBuilder builder)
    {
        builder.Append("(option ");
        Type.WriteNested(builder);
        builder.Append(')');
    }
}

/// <summary>A <c>result</c> type: a success with an optional value, or an error with an optional value.</summary>
public sealed class ComponentResultType : ComponentValueType
{
    /// <summary>Initializes a new instance of the <see cref="ComponentResultType"/> class.</summary>
    /// <param name="ok">The type of the value of a success, or null.</param>
    /// <param name="error">The type of the value of an error, or null.</param>
    /// <exception cref="ArgumentException">The type is too large, or its types are nested too deeply.</exception>
    public ComponentResultType(ComponentValueType? ok, ComponentValueType? error)
        : base(ComponentValueTypeKind.Result)
    {
        Ok = ok;
        Error = error;
        AddType(ok);
        AddType(error);
        CheckLimits(ok is null || (error is not null && error.Size > ok.Size) ? nameof(error) : nameof(ok));
    }

    private protected override ComponentValueType Despecialize() => ComponentVariantType.CreateUnchecked([new("ok", Ok), new("error", Error)]);

    /// <summary>Gets the type of the value of a success, or null.</summary>
    public ComponentValueType? Ok { get; }

    /// <summary>Gets the type of the value of an error, or null.</summary>
    public ComponentValueType? Error { get; }

    /// <inheritdoc/>
    public override bool Equals(ComponentValueType? other) => other is ComponentResultType result && AreEqual(result.Ok, Ok) && AreEqual(result.Error, Error);

    /// <inheritdoc/>
    public override int GetHashCode() => CachedHashCode;

    private protected override int ComputeHashCode() => HashCode.Combine(Kind, Ok, Error);

    internal override void Write(StringBuilder builder)
    {
        builder.Append("(result");
        if (Ok is { } ok)
        {
            builder.Append(' ');
            ok.WriteNested(builder);
        }

        if (Error is { } error)
        {
            builder.Append(" (error ");
            error.WriteNested(builder);
            builder.Append(')');
        }

        builder.Append(')');
    }
}

/// <summary>A handle type: <c>own</c> or <c>borrow</c> of a resource type.</summary>
public abstract class ComponentHandleType : ComponentValueType
{
    private protected ComponentHandleType(ComponentValueTypeKind kind, ComponentResourceType resource)
        : base(kind)
    {
        ArgumentNullException.ThrowIfNull(resource);
        Resource = resource;
        Features = kind switch
        {
            ComponentValueTypeKind.Own => ComponentTypeFeatures.Own,
            _ => resource.Is64 ? ComponentTypeFeatures.Borrow | ComponentTypeFeatures.WideBorrow : ComponentTypeFeatures.Borrow,
        };
    }

    /// <summary>Gets the resource type of the handle.</summary>
    public ComponentResourceType Resource { get; }

    /// <inheritdoc/>
    public override bool Equals(ComponentValueType? other) => other is ComponentHandleType handle && handle.Kind == Kind && ReferenceEquals(handle.Resource, Resource);

    /// <inheritdoc/>
    public override int GetHashCode() => CachedHashCode;

    private protected override int ComputeHashCode() => HashCode.Combine(Kind, System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(Resource));

    internal override void Write(StringBuilder builder) => builder.Append(Kind == ComponentValueTypeKind.Own ? "(own " : "(borrow ").Append(Resource.Name ?? "resource").Append(')');
}

/// <summary>An <c>own</c> handle type: the receiver owns the resource and must drop it.</summary>
public sealed class ComponentOwnType : ComponentHandleType
{
    /// <summary>Initializes a new instance of the <see cref="ComponentOwnType"/> class.</summary>
    /// <param name="resource">The resource type.</param>
    public ComponentOwnType(ComponentResourceType resource)
        : base(ComponentValueTypeKind.Own, resource)
    {
    }
}

/// <summary>A <c>borrow</c> handle type: the receiver can use the resource during the call.</summary>
public sealed class ComponentBorrowType : ComponentHandleType
{
    /// <summary>Initializes a new instance of the <see cref="ComponentBorrowType"/> class.</summary>
    /// <param name="resource">The resource type.</param>
    public ComponentBorrowType(ComponentResourceType resource)
        : base(ComponentValueTypeKind.Borrow, resource)
    {
    }
}

/// <summary>An asynchronous value type: a <c>stream</c> or a <c>future</c> of an optional element type.</summary>
public abstract class ComponentAsyncValueType : ComponentValueType
{
    private protected ComponentAsyncValueType(ComponentValueTypeKind kind, ComponentValueType? elementType)
        : base(kind)
    {
        ElementType = elementType;

        // The value is a handle: the elements are not part of it
        AddType(elementType, ComponentTypeFeatures.Pointer | ComponentTypeFeatures.WideBorrow);
        Features |= ComponentTypeFeatures.AsyncValue;
        CheckLimits(nameof(elementType));
    }

    /// <summary>Gets the type of the elements, or null.</summary>
    public ComponentValueType? ElementType { get; }

    /// <inheritdoc/>
    public override bool Equals(ComponentValueType? other) => other is ComponentAsyncValueType value && value.Kind == Kind && AreEqual(value.ElementType, ElementType);

    /// <inheritdoc/>
    public override int GetHashCode() => CachedHashCode;

    private protected override int ComputeHashCode() => HashCode.Combine(Kind, ElementType);

    internal override void Write(StringBuilder builder)
    {
        builder.Append(Kind == ComponentValueTypeKind.Stream ? "(stream" : "(future");
        if (ElementType is { } element)
        {
            builder.Append(' ');
            element.WriteNested(builder);
        }

        builder.Append(')');
    }
}

/// <summary>A <c>stream</c> type: values of an element type that a writer copies to a reader over time.</summary>
public sealed class ComponentStreamType : ComponentAsyncValueType
{
    /// <summary>Initializes a new instance of the <see cref="ComponentStreamType"/> class.</summary>
    /// <param name="elementType">The type of the elements, or null.</param>
    /// <exception cref="ArgumentException">The type is too large, or its types are nested too deeply.</exception>
    public ComponentStreamType(ComponentValueType? elementType)
        : base(ComponentValueTypeKind.Stream, elementType)
    {
    }
}

/// <summary>A <c>future</c> type: a value of an element type that a writer gives to a reader once.</summary>
public sealed class ComponentFutureType : ComponentAsyncValueType
{
    /// <summary>Initializes a new instance of the <see cref="ComponentFutureType"/> class.</summary>
    /// <param name="elementType">The type of the value, or null.</param>
    /// <exception cref="ArgumentException">The type is too large, or its types are nested too deeply.</exception>
    public ComponentFutureType(ComponentValueType? elementType)
        : base(ComponentValueTypeKind.Future, elementType)
    {
    }
}

/// <summary>A <c>map</c> type: entries of a key and a value.</summary>
public sealed class ComponentMapType : ComponentValueType
{
    /// <summary>Initializes a new instance of the <see cref="ComponentMapType"/> class.</summary>
    /// <param name="keyType">The type of the keys.</param>
    /// <param name="valueType">The type of the values.</param>
    /// <exception cref="ArgumentException">The type is too large, or its types are nested too deeply.</exception>
    public ComponentMapType(ComponentValueType keyType, ComponentValueType valueType)
        : base(ComponentValueTypeKind.Map)
    {
        ArgumentNullException.ThrowIfNull(keyType);
        ArgumentNullException.ThrowIfNull(valueType);
        KeyType = keyType;
        ValueType = valueType;
        AddType(keyType, ComponentTypeFeatures.WideBorrow);
        AddType(valueType, ComponentTypeFeatures.WideBorrow);
        Features |= ComponentTypeFeatures.Pointer;
        CheckLimits(keyType.Size > valueType.Size ? nameof(keyType) : nameof(valueType));
    }

    private protected override ComponentValueType Despecialize() => new ComponentListType(new ComponentRecordType(ComponentTupleType.CreateUnchecked([KeyType, ValueType])));

    /// <summary>Gets the type of the keys.</summary>
    public ComponentValueType KeyType { get; }

    /// <summary>Gets the type of the values.</summary>
    public ComponentValueType ValueType { get; }

    /// <inheritdoc/>
    public override bool Equals(ComponentValueType? other) => other is ComponentMapType map && AreEqual(map.KeyType, KeyType) && AreEqual(map.ValueType, ValueType);

    /// <inheritdoc/>
    public override int GetHashCode() => CachedHashCode;

    private protected override int ComputeHashCode() => HashCode.Combine(Kind, KeyType, ValueType);

    internal override void Write(StringBuilder builder)
    {
        builder.Append("(map ");
        KeyType.WriteNested(builder);
        builder.Append(' ');
        ValueType.WriteNested(builder);
        builder.Append(')');
    }
}

/// <summary>
/// A resource type: an abstract type whose values are handles (<see cref="ComponentOwnType"/>, <see cref="ComponentBorrowType"/>).
/// Resource types are compared by identity: each resource type definition of a component instance, and each resource type
/// created by the host, is a distinct type.
/// </summary>
public sealed class ComponentResourceType : ComponentType
{
    /// <summary>Creates a resource type implemented by the host: the representation of its resources is a .NET object.</summary>
    /// <param name="name">The name of the type, for the diagnostics.</param>
    /// <param name="destructor">The action called when the last owned handle of a resource is dropped, or null.</param>
    public ComponentResourceType(string? name = null, Action<ComponentResource>? destructor = null)
    {
        Name = name;
        HostDestructor = destructor;
        Features = ComponentTypeFeatures.Resource;
    }

    internal ComponentResourceType(string? name, Runtime.ComponentInstanceState? implementation, bool is64, WasmFunction? destructor)
    {
        Name = name;
        Implementation = implementation;
        Is64 = is64;
        Destructor = destructor;
        Features = ComponentTypeFeatures.Resource;
    }

    /// <summary>Gets the name of the type, for the diagnostics.</summary>
    public string? Name { get; }

    /// <summary>Gets whether the resources of the type are implemented by the host.</summary>
    public bool IsHostResource => Implementation is null && !IsAbstract;

    /// <summary>The component instance that defines the type, or null for a host resource type.</summary>
    internal Runtime.ComponentInstanceState? Implementation { get; }

    /// <summary>Whether the representation of the resources is an <c>i64</c> (else an <c>i32</c>).</summary>
    internal bool Is64 { get; }

    /// <summary>The destructor of a resource type defined by a component, or null.</summary>
    internal WasmFunction? Destructor { get; }

    /// <summary>The destructor of a resource type created by the host, or null.</summary>
    internal Action<ComponentResource>? HostDestructor { get; }

    /// <summary>Whether the type is an abstract type created by the validation of an import or an export (<c>sub resource</c>).</summary>
    internal bool IsAbstract { get; init; }

    /// <summary>
    /// The resource type that the type is an alias of, or the type itself. The validation gives a new identity to each
    /// type that is imported or exported (the identity names the type), but the aliases of a resource type are equal.
    /// </summary>
    internal ComponentResourceType Root => AliasOf ?? this;

    private ComponentResourceType? AliasOf { get; init; }

    /// <summary>Creates an alias of the type: a type with a new identity, equal to the type.</summary>
    internal ComponentResourceType CreateAlias() => new(Name, Implementation, Is64, Destructor) { IsAbstract = IsAbstract, AliasOf = Root };

    /// <inheritdoc/>
    public override string ToString() => Name ?? "resource";

    internal override void Write(StringBuilder builder) => builder.Append(Name ?? "resource");
}

/// <summary>A function type of the component model: named parameters, an optional result, and whether it is asynchronous.</summary>
public sealed class ComponentFunctionType : ComponentType, IEquatable<ComponentFunctionType>
{
    // The canonical ABI uses them at each call
    private ComponentValueType[]? _parameterTypes;
    private ComponentValueType[]? _resultTypes;
    private ComponentTupleType? _parameterTuple;
    private ComponentTupleType? _resultTuple;
    private int _flatParameterCount = -1;
    private int _flatResultCount = -1;

    /// <summary>Initializes a new instance of the <see cref="ComponentFunctionType"/> class.</summary>
    /// <param name="parameters">The parameters.</param>
    /// <param name="result">The type of the result, or null.</param>
    /// <param name="isAsync">Whether the function is asynchronous (<c>async</c>).</param>
    public ComponentFunctionType(IEnumerable<ComponentField> parameters, ComponentValueType? result, bool isAsync = false)
    {
        ArgumentNullException.ThrowIfNull(parameters);
        Parameters = [.. parameters];
        Result = result;
        IsAsync = isAsync;
        foreach (var parameter in Parameters)
        {
            AddType(parameter.Type);
        }

        ParameterFeatures = Features;
        if (result is not null)
        {
            AddType(result);
        }
    }

    /// <summary>What the types of the parameters contain.</summary>
    internal ComponentTypeFeatures ParameterFeatures { get; }

    /// <summary>What the type of the result contains.</summary>
    internal ComponentTypeFeatures ResultFeatures => Result?.Features ?? ComponentTypeFeatures.None;

    private void AddType(ComponentValueType type)
    {
        AddSize(type.Size);
        Depth = Math.Max(Depth, type.Depth);
        Features |= type.Features;
    }

    /// <summary>Gets the parameters.</summary>
    public ImmutableArray<ComponentField> Parameters { get; }

    /// <summary>Gets the type of the result, or null.</summary>
    public ComponentValueType? Result { get; }

    /// <summary>Gets whether the function is asynchronous (<c>async</c>).</summary>
    public bool IsAsync { get; }

    /// <summary>The types of the parameters: always the same array, which must not be modified.</summary>
    internal ComponentValueType[] ParameterTypes => _parameterTypes ??= [.. Parameters.Select(parameter => parameter.Type)];

    /// <summary>The types of the results, none or one: always the same array, which must not be modified.</summary>
    internal ComponentValueType[] ResultTypes => _resultTypes ??= Result is null ? [] : [Result];

    /// <summary>The type of the parameters in the memory, when they are too many core values.</summary>
    internal ComponentTupleType ParameterTuple => _parameterTuple ??= ComponentTupleType.CreateUnchecked([.. ParameterTypes]);

    /// <summary>The type of the results in the memory, when they are too many core values.</summary>
    internal ComponentTupleType ResultTuple => _resultTuple ??= ComponentTupleType.CreateUnchecked([.. ResultTypes]);

    /// <summary>The number of core values of the parameters (see <see cref="ComponentTypeLayout.FlatCount"/>).</summary>
    internal int FlatParameterCount => _flatParameterCount >= 0 ? _flatParameterCount : _flatParameterCount = GetFlatCount(ParameterTypes);

    /// <summary>The number of core values of the results (see <see cref="ComponentTypeLayout.FlatCount"/>).</summary>
    internal int FlatResultCount => _flatResultCount >= 0 ? _flatResultCount : _flatResultCount = GetFlatCount(ResultTypes);

    // The number of core values does not depend on the memory (it changes their types only)
    private static int GetFlatCount(ComponentValueType[] types)
    {
        var count = 0;
        foreach (var type in types)
        {
            count = Math.Min(count + type.GetLayout(is64: false).FlatCount, ComponentTypeLayout.TooManyFlatValues);
        }

        return count;
    }

    /// <inheritdoc/>
    public bool Equals([NotNullWhen(true)] ComponentFunctionType? other)
    {
        if (ReferenceEquals(this, other))
            return true;

        if (other is null || other.IsAsync != IsAsync || other.Parameters.Length != Parameters.Length || !ComponentValueType.AreEqual(other.Result, Result))
            return false;

        for (var i = 0; i < Parameters.Length; i++)
        {
            if (!string.Equals(Parameters[i].Name, other.Parameters[i].Name, StringComparison.Ordinal) || !ComponentValueType.AreEqual(Parameters[i].Type, other.Parameters[i].Type))
                return false;
        }

        return true;
    }

    /// <inheritdoc/>
    public override bool Equals([NotNullWhen(true)] object? obj) => obj is ComponentFunctionType other && Equals(other);

    /// <inheritdoc/>
    public override int GetHashCode()
    {
        var hash = new HashCode();
        hash.Add(IsAsync);
        hash.Add(Result);
        foreach (var parameter in Parameters)
        {
            hash.Add(parameter.Name, StringComparer.Ordinal);
            hash.Add(parameter.Type);
        }

        return hash.ToHashCode();
    }

    /// <summary>Returns the type in the text format. The text of a very large type is truncated.</summary>
    public override string ToString() => GetText();

    internal override void Write(StringBuilder builder)
    {
        builder.Append(IsAsync ? "(func async" : "(func");
        foreach (var parameter in Parameters)
        {
            builder.Append(" (param \"").Append(parameter.Name).Append("\" ");
            parameter.Type.WriteNested(builder);
            builder.Append(')');
        }

        if (Result is { } result)
        {
            builder.Append(" (result ");
            result.WriteNested(builder);
            builder.Append(')');
        }

        builder.Append(')');
    }
}

/// <summary>The kinds of the definitions that a component imports or exports.</summary>
public enum ComponentExternKind
{
    /// <summary>A core module.</summary>
    CoreModule,

    /// <summary>A function.</summary>
    Function,

    /// <summary>A value.</summary>
    Value,

    /// <summary>A type.</summary>
    Type,

    /// <summary>A component.</summary>
    Component,

    /// <summary>An instance.</summary>
    Instance,
}

/// <summary>The type of an import or an export of a component, of an instance or of a component type.</summary>
public sealed class ComponentExternType
{
    internal ComponentExternType(ComponentExternKind kind, ComponentType? type, ComponentValueType? valueType = null, ComponentModuleType? moduleType = null)
    {
        Kind = kind;
        Type = type;
        ValueType = valueType;
        ModuleType = moduleType;
    }

    /// <summary>Gets the kind of the definition.</summary>
    public ComponentExternKind Kind { get; }

    /// <summary>
    /// Gets the type: a <see cref="ComponentFunctionType"/>, a <see cref="ComponentInstanceType"/>, a
    /// <see cref="ComponentComponentType"/>, or for a type, the type it is equal to (a <see cref="ComponentResourceType"/>
    /// for the abstract resource types); null for a core module or a value.
    /// </summary>
    public ComponentType? Type { get; }

    /// <summary>Gets the type of a value, or null.</summary>
    public ComponentValueType? ValueType { get; }

    /// <summary>Gets the type of a core module, or null.</summary>
    public ComponentModuleType? ModuleType { get; }

    /// <inheritdoc/>
    public override string ToString() => Kind switch
    {
        ComponentExternKind.CoreModule => "(core module)",
        ComponentExternKind.Value => "(value " + ValueType + ")",
        ComponentExternKind.Type => "(type " + Type + ")",
        _ => Type?.ToString() ?? Kind.ToString(),
    };

    internal ComponentTypeFeatures Features => (Type?.Features ?? ComponentTypeFeatures.None) | (ValueType?.Features ?? ComponentTypeFeatures.None);

    /// <summary>The size of the type (see <see cref="ComponentType.Size"/>). A core module is one node: it does not refer to types of components.</summary>
    internal int Size => Type?.Size ?? ValueType?.Size ?? 1;

    /// <summary>The nesting of the component types and of the instance types.</summary>
    internal int ContainerDepth => Type is ComponentInstanceType or ComponentComponentType ? Type.Depth : 0;

    internal void WriteNested(StringBuilder builder)
    {
        switch (Kind)
        {
            case ComponentExternKind.CoreModule:
                builder.Append("(core module)");
                break;
            case ComponentExternKind.Value:
                builder.Append("(value ");
                ValueType?.WriteNested(builder);
                builder.Append(')');
                break;
            case ComponentExternKind.Type:
                builder.Append("(type ");
                Type?.WriteNested(builder);
                builder.Append(')');
                break;
            default:
                Type?.WriteNested(builder);
                break;
        }
    }
}

/// <summary>A named import or export of a component, of an instance or of a component type.</summary>
/// <param name="Name">The name.</param>
/// <param name="Type">The type.</param>
public readonly record struct ComponentExternDescriptor(string Name, ComponentExternType Type);

/// <summary>The type of a component instance: its exports.</summary>
public sealed class ComponentInstanceType : ComponentType
{
    private readonly ComponentExternTable _exports;

    internal ComponentInstanceType(IEnumerable<ComponentExternDescriptor> exports)
    {
        Exports = [.. exports];
        _exports = new ComponentExternTable(Exports);
        foreach (var export in Exports)
        {
            AddSize(export.Type.Size);
            Depth = Math.Max(Depth, export.Type.ContainerDepth + 1);
            Features |= export.Type.Features;
        }
    }

    /// <summary>Gets the exports.</summary>
    public ImmutableArray<ComponentExternDescriptor> Exports { get; }

    /// <summary>The resource types that the type defines (abstract exports): each import of the type defines new resource types.</summary>
    internal ImmutableArray<ComponentResourceType> DefinedResources { get; init; } = [];

    /// <summary>Returns the export whose name is <paramref name="name"/>, or null.</summary>
    /// <param name="name">The name of the export.</param>
    public ComponentExternType? GetExport(string name) => _exports.Find(name);

    /// <summary>Returns the type in the text format. The text of a very large type is truncated.</summary>
    public override string ToString() => GetText();

    internal override void Write(StringBuilder builder)
    {
        builder.Append("(instance");
        foreach (var export in Exports)
        {
            builder.Append(" (export \"").Append(export.Name).Append("\" ");
            export.Type.WriteNested(builder);
            builder.Append(')');
        }

        builder.Append(')');
    }
}

/// <summary>The type of a component: its imports and its exports.</summary>
public sealed class ComponentComponentType : ComponentType
{
    private readonly ComponentExternTable _imports;
    private readonly ComponentExternTable _exports;

    internal ComponentComponentType(IEnumerable<ComponentExternDescriptor> imports, IEnumerable<ComponentExternDescriptor> exports)
    {
        Imports = [.. imports];
        Exports = [.. exports];
        _imports = new ComponentExternTable(Imports);
        _exports = new ComponentExternTable(Exports);
        AddTypes(Imports);
        AddTypes(Exports);
    }

    private void AddTypes(ImmutableArray<ComponentExternDescriptor> descriptors)
    {
        foreach (var descriptor in descriptors)
        {
            AddSize(descriptor.Type.Size);
            Depth = Math.Max(Depth, descriptor.Type.ContainerDepth + 1);
            Features |= descriptor.Type.Features;
        }
    }

    /// <summary>Returns the import whose name is <paramref name="name"/>, or null.</summary>
    internal ComponentExternType? GetImport(string name) => _imports.Find(name);

    /// <summary>Returns the export whose name is <paramref name="name"/>, or null.</summary>
    internal ComponentExternType? GetExport(string name) => _exports.Find(name);

    /// <summary>Gets the imports.</summary>
    public ImmutableArray<ComponentExternDescriptor> Imports { get; }

    /// <summary>Gets the exports.</summary>
    public ImmutableArray<ComponentExternDescriptor> Exports { get; }

    /// <summary>The resource types of the imports: the instantiation replaces them with the resource types of the arguments.</summary>
    internal ImmutableArray<ComponentResourceType> ImportedResources { get; init; } = [];

    /// <summary>The resource types that the component defines: each instantiation creates new resource types.</summary>
    internal ImmutableArray<ComponentResourceType> DefinedResources { get; init; } = [];

    /// <summary>Returns the type in the text format. The text of a very large type is truncated.</summary>
    public override string ToString() => GetText();

    internal override void Write(StringBuilder builder)
    {
        builder.Append("(component");
        Write(builder, " (import \"", Imports);
        Write(builder, " (export \"", Exports);
        builder.Append(')');
    }

    private static void Write(StringBuilder builder, string prefix, ImmutableArray<ComponentExternDescriptor> descriptors)
    {
        foreach (var descriptor in descriptors)
        {
            builder.Append(prefix).Append(descriptor.Name).Append("\" ");
            descriptor.Type.WriteNested(builder);
            builder.Append(')');
        }
    }
}

/// <summary>The type of a core module: its imports and its exports.</summary>
public sealed class ComponentModuleType
{
    private Dictionary<(string Module, string Name), WasmImport>? _importsByName;
    private Dictionary<string, WasmExternType>? _exportsByName;

    internal ComponentModuleType(IEnumerable<WasmImport> imports, IEnumerable<WasmExport> exports)
    {
        Imports = [.. imports];
        Exports = [.. exports];
    }

    /// <summary>Gets the imports.</summary>
    public ImmutableArray<WasmImport> Imports { get; }

    /// <summary>Gets the exports.</summary>
    public ImmutableArray<WasmExport> Exports { get; }

    /// <summary>The imports by name: always the same dictionary, which must not be modified.</summary>
    internal Dictionary<(string Module, string Name), WasmImport> ImportsByName
    {
        get
        {
            if (_importsByName is not { } imports)
            {
                imports = new Dictionary<(string Module, string Name), WasmImport>(Imports.Length);
                foreach (var import in Imports)
                {
                    _ = imports.TryAdd((import.Module, import.Name), import);
                }

                _importsByName = imports;
            }

            return imports;
        }
    }

    /// <summary>The types of the exports by name, shared by all the instances of the module: always the same dictionary, which must not be modified.</summary>
    internal Dictionary<string, WasmExternType> ExportsByName
    {
        get
        {
            if (_exportsByName is not { } exports)
            {
                exports = new Dictionary<string, WasmExternType>(Exports.Length, StringComparer.Ordinal);
                foreach (var export in Exports)
                {
                    _ = exports.TryAdd(export.Name, export.Type);
                }

                _exportsByName = exports;
            }

            return exports;
        }
    }
}

/// <summary>Finds the imports or the exports of a type by name.</summary>
internal sealed class ComponentExternTable(ImmutableArray<ComponentExternDescriptor> descriptors)
{
    private Dictionary<string, ComponentExternType>? _types;

    /// <summary>Returns the type of the first import or export whose name is <paramref name="name"/>, or null.</summary>
    public ComponentExternType? Find(string name)
    {
        // A few comparisons are faster than a lookup
        if (descriptors.Length <= 8)
        {
            foreach (var descriptor in descriptors)
            {
                if (string.Equals(descriptor.Name, name, StringComparison.Ordinal))
                    return descriptor.Type;
            }

            return null;
        }

        if (_types is not { } types)
        {
            types = new Dictionary<string, ComponentExternType>(descriptors.Length, StringComparer.Ordinal);
            foreach (var descriptor in descriptors)
            {
                _ = types.TryAdd(descriptor.Name, descriptor.Type);
            }

            _types = types;
        }

        return types.GetValueOrDefault(name);
    }
}
