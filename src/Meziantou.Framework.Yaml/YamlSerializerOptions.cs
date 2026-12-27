using System.Collections.ObjectModel;
using System.Diagnostics.CodeAnalysis;
using Meziantou.Framework.Yaml.Serialization;

namespace Meziantou.Framework.Yaml;

/// <summary>
/// Configures the behavior of <see cref="YamlSerializer"/> operations.
/// </summary>
public sealed record YamlSerializerOptions
{
    private static readonly YamlConverter[] EmptyConverters = [];
    private static readonly ReadOnlyCollection<YamlConverter> EmptyConvertersReadOnly = Array.AsReadOnly(EmptyConverters);
    private static readonly ReadOnlyCollection<YamlTypeClassifierFactory> EmptyTypeClassifiersReadOnly = Array.AsReadOnly(Array.Empty<YamlTypeClassifierFactory>());

    /// <summary>Gets a default options instance.</summary>
    public static YamlSerializerOptions Default { get; } = new();

    private readonly ReadOnlyCollection<YamlConverter> _convertersReadOnly = EmptyConvertersReadOnly;
    private readonly ReadOnlyCollection<YamlTypeClassifierFactory> _typeClassifiersReadOnly = EmptyTypeClassifiersReadOnly;

    /// <summary>Gets the custom converters.</summary>
    /// <remarks>Converters are evaluated in order and take precedence over built-in converters.</remarks>
    /// <exception cref="ArgumentNullException">Value is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException">A converter entry is <see langword="null"/>.</exception>
    public IReadOnlyList<YamlConverter> Converters
    {
        get => _convertersReadOnly;
        init
        {
            ArgumentNullException.ThrowIfNull(value);
            if (value.Count == 0)
            {
                _convertersReadOnly = EmptyConvertersReadOnly;
                return;
            }

            var copy = new YamlConverter[value.Count];
            for (var i = 0; i < value.Count; i++)
            {
                var converter = value[i];
                if (converter is null)
                {
                    throw new ArgumentException("Converters cannot contain null entries.", nameof(value));
                }

                copy[i] = converter;
            }

            _convertersReadOnly = Array.AsReadOnly(copy);
        }
    }

    /// <summary>Gets the type classifier factories used to select a C# union case from a YAML payload.</summary>
    /// <remarks>
    /// Factories are evaluated in order, and the first one accepting a type classifies it. Without a factory, union
    /// cases are selected by YAML shape alone and a payload matching several cases fails to deserialize. Register
    /// <see cref="YamlUnionTypeStructuralClassifier"/> to also tell mapping cases apart by their keys.
    /// </remarks>
    /// <exception cref="ArgumentNullException">Value is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException">A factory entry is <see langword="null"/>.</exception>
    public IReadOnlyList<YamlTypeClassifierFactory> TypeClassifiers
    {
        get => _typeClassifiersReadOnly;
        init
        {
            ArgumentNullException.ThrowIfNull(value);
            if (value.Count == 0)
            {
                _typeClassifiersReadOnly = EmptyTypeClassifiersReadOnly;
                return;
            }

            var copy = new YamlTypeClassifierFactory[value.Count];
            for (var i = 0; i < value.Count; i++)
            {
                copy[i] = value[i] ?? throw new ArgumentException("Type classifiers cannot contain null entries.", nameof(value));
            }

            _typeClassifiersReadOnly = Array.AsReadOnly(copy);
        }
    }

    /// <summary>Gets or sets the policy used to convert CLR property names.</summary>
    public YamlNamingPolicy? PropertyNamingPolicy { get; init; }

    /// <summary>Gets or sets an optional name for the YAML source.</summary>
    /// <remarks>
    /// This value is used to annotate <see cref="YamlException"/> messages with a source name
    /// (for example, a file path) when reporting parse errors.
    /// </remarks>
    public string? SourceName { get; init; }

    /// <summary>Gets or sets the policy used to convert dictionary keys during serialization.</summary>
    public YamlNamingPolicy? DictionaryKeyPolicy { get; init; }

    /// <summary>Gets or sets a value indicating whether property name matching is case-insensitive.</summary>
    public bool PropertyNameCaseInsensitive { get; init; }

    /// <summary>Gets or sets a value indicating whether public fields are included during serialization and deserialization.</summary>
    public bool IncludeFields { get; init; }

    /// <summary>Gets or sets a value indicating whether read-only fields are ignored during serialization.</summary>
    public bool IgnoreReadOnlyFields { get; init; }

    /// <summary>Gets or sets a value indicating whether read-only properties are ignored during serialization.</summary>
    public bool IgnoreReadOnlyProperties { get; init; }

    /// <summary>Gets or sets a value indicating whether required constructor parameters must be present during deserialization.</summary>
    public bool RespectRequiredConstructorParameters { get; init; } = true;

    /// <summary>Gets or sets a value indicating whether nullable annotations are enforced during serialization and deserialization.</summary>
    public bool RespectNullableAnnotations { get; init; } = true;

    /// <summary>Gets or sets how unmapped YAML members are handled during object deserialization.</summary>
    /// <remarks>Extension data members still capture unmatched properties when present.</remarks>
    public YamlUnmappedMemberHandling UnmappedMemberHandling { get; init; } = YamlUnmappedMemberHandling.Skip;

    /// <summary>Gets or sets the preferred object creation handling for properties and fields during deserialization.</summary>
    /// <remarks>
    /// A member-level or type-level <see cref="YamlObjectCreationHandlingAttribute"/> overrides this setting.
    /// The default behavior is <see cref="YamlObjectCreationHandling.Replace"/>.
    /// </remarks>
    public YamlObjectCreationHandling PreferredObjectCreationHandling { get; init; } = YamlObjectCreationHandling.Replace;

    /// <summary>Gets or sets the default ignore condition for null/default values.</summary>
    public YamlIgnoreCondition DefaultIgnoreCondition { get; init; }

    /// <summary>Gets or sets a value indicating whether output should be indented.</summary>
    /// <remarks>
    /// <para>
    /// When <see langword="true"/>, collections are written using the block style and nested collections are indented by
    /// <see cref="IndentSize"/> columns.
    /// </para>
    /// <para>
    /// When <see langword="false"/>, collections are written using the flow style, which keeps the whole document on a single
    /// line: <c>{a: {b: 1}, c: [2, 3]}</c>. Block YAML expresses nesting through indentation, so the flow style is what makes
    /// unindented output possible. <see cref="IndentSize"/>, <see cref="BlockSequenceMappingStyle"/>, and
    /// <see cref="BlockSequenceSequenceStyle"/> only apply to the block style and are ignored.
    /// </para>
    /// </remarks>
    public bool WriteIndented { get; init; } = true;

    /// <summary>
    /// Gets or sets the number of spaces to use when <see cref="WriteIndented"/> is enabled.
    /// </summary>
    /// <exception cref="ArgumentOutOfRangeException">Value is less than 1.</exception>
    public int IndentSize
    {
        get;
        init
        {
            if (value < 1)
            {
                throw new ArgumentOutOfRangeException(nameof(value), value, "Indent size must be at least 1.");
            }

            field = value;
        }
    } = 2;

    /// <summary>
    /// Gets or sets a value indicating whether a block sequence that is the value of a mapping key is indented
    /// relative to that mapping.
    /// </summary>
    /// <remarks>
    /// <para>
    /// A block sequence used as a mapping value does not need its own indentation level: YAML allows the sequence
    /// dashes to sit at the indentation of the parent mapping. When <see langword="false"/>, the dashes are written
    /// at the indentation of the parent mapping instead of being indented by <see cref="IndentSize"/> columns.
    /// </para>
    /// <para>
    /// This option only affects sequences written as a mapping value. A sequence nested inside another sequence is
    /// always indented past its parent dash, because YAML has no unindented form for it. This option is ignored when
    /// <see cref="WriteIndented"/> is disabled, because the flow style has no sequence dash.
    /// </para>
    /// </remarks>
    public bool IndentBlockSequences { get; init; } = true;

    /// <summary>Gets or sets member ordering behavior for emitted mappings.</summary>
    public YamlMappingOrderPolicy MappingOrder { get; init; } = YamlMappingOrderPolicy.Declaration;

    /// <summary>Gets or sets how mappings are emitted when they appear as items in block sequences.</summary>
    /// <remarks>
    /// The default is <see cref="YamlSequenceItemStyle.Compact"/>, which emits the first mapping key on the same
    /// line as the sequence dash when possible. This option is ignored when <see cref="WriteIndented"/> is disabled,
    /// because the flow style has no sequence dash.
    /// </remarks>
    /// <exception cref="ArgumentOutOfRangeException">Value is not a defined <see cref="YamlSequenceItemStyle"/>.</exception>
    public YamlSequenceItemStyle BlockSequenceMappingStyle
    {
        get;
        init
        {
            ValidateSequenceItemStyle(value, nameof(value));
            field = value;
        }
    } = YamlSequenceItemStyle.Compact;

    /// <summary>Gets or sets how nested sequences are emitted when they appear as items in block sequences.</summary>
    /// <remarks>
    /// The default is <see cref="YamlSequenceItemStyle.Expanded"/>, which keeps nested sequence items on lines
    /// following the parent sequence dash. This option is ignored when <see cref="WriteIndented"/> is disabled,
    /// because the flow style has no sequence dash.
    /// </remarks>
    /// <exception cref="ArgumentOutOfRangeException">Value is not a defined <see cref="YamlSequenceItemStyle"/>.</exception>
    public YamlSequenceItemStyle BlockSequenceSequenceStyle
    {
        get;
        init
        {
            ValidateSequenceItemStyle(value, nameof(value));
            field = value;
        }
    } = YamlSequenceItemStyle.Expanded;

    /// <summary>Gets or sets the schema used for scalar resolution.</summary>
    public YamlSchemaKind Schema { get; init; } = YamlSchemaKind.Core;

    /// <summary>
    /// Gets or sets a value indicating whether scalar deserialization should resolve through <see cref="Schema"/>.
    /// </summary>
    /// <remarks>
    /// When <see langword="false"/>, built-in converters use a fast span-based path for common YAML 1.2 scalars while still honoring quoted scalars as strings.
    /// When <see langword="true"/>, scalar resolution goes through the selected <see cref="Schema"/>.
    /// </remarks>
    public bool UseSchema { get; init; }

    /// <summary>Gets or sets behavior when duplicate mapping keys are encountered while reading.</summary>
    public YamlDuplicateKeyHandling DuplicateKeyHandling { get; init; } = YamlDuplicateKeyHandling.Error;

    /// <summary>Gets or sets a value indicating whether unregistered runtime type names from YAML tags are allowed during deserialization.</summary>
    /// <remarks>Enabling this option allows tag-based type name activation and should only be used with trusted YAML input.</remarks>
    public bool UnsafeAllowDeserializeFromTagTypeName { get; init; }

    /// <summary>Gets scalar style preferences for serialization.</summary>
    /// <exception cref="ArgumentNullException">Value is <see langword="null"/>.</exception>
    public YamlScalarStylePreferences ScalarStylePreferences
    {
        get;
        init => field = value ?? throw new ArgumentNullException(nameof(value));
    } = new();

    /// <summary>Gets polymorphism options.</summary>
    /// <remarks>
    /// The assigned instance becomes read-only: its <see cref="YamlPolymorphismOptions.DerivedTypeMappings"/> are
    /// copied, and changing them afterwards throws <see cref="NotSupportedException"/>. This keeps options that are
    /// already in use, and the copies made from them with a <see langword="with"/> expression, from changing.
    /// </remarks>
    /// <exception cref="ArgumentNullException">Value is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException">A derived type mapping has a <see langword="null"/> list or a <see langword="null"/> entry.</exception>
    public YamlPolymorphismOptions PolymorphismOptions
    {
        get;
        init
        {
            ArgumentNullException.ThrowIfNull(value);
            value.MakeReadOnly(nameof(value));
            field = value;
        }
    } = YamlPolymorphismOptions.ReadOnlyDefault;

    /// <summary>Gets or sets object reference handling behavior.</summary>
    public YamlReferenceHandling ReferenceHandling { get; init; }

    /// <summary>Gets or sets the maximum allowed nesting depth for YAML mappings and sequences during serialization and deserialization.</summary>
    /// <remarks>
    /// A value of <c>0</c> uses the default limit of 64. In the document object model, the limit includes the copies of the
    /// anchored nodes that the aliases create.
    /// </remarks>
    /// <exception cref="ArgumentOutOfRangeException">Value is less than 0.</exception>
    public int MaxDepth
    {
        get;
        init
        {
            YamlDepthHelper.ValidateMaxDepth(value, nameof(value));
            field = value;
        }
    }

    /// <summary>
    /// Gets or sets a value indicating whether YAML anchors (<c>&amp;name</c>) are allowed during deserialization.
    /// </summary>
    /// <remarks>
    /// When <see langword="false"/>, encountering a node that declares an anchor throws a <see cref="YamlException"/>.
    /// </remarks>
    public bool AllowAnchors { get; init; } = true;

    /// <summary>
    /// Gets or sets a value indicating whether YAML aliases (<c>*name</c>) are allowed during deserialization.
    /// </summary>
    /// <remarks>
    /// When <see langword="false"/>, encountering an alias throws a <see cref="YamlException"/>.
    /// </remarks>
    public bool AllowAliases { get; init; } = true;

    /// <summary>
    /// Gets or sets the maximum number of nodes that aliases are allowed to materialize while building a
    /// <see cref="Meziantou.Framework.Yaml.Nodes.YamlNode"/> document object model.
    /// </summary>
    /// <remarks>
    /// <para>A value of <c>0</c> uses the default limit of 100000.</para>
    /// <para>
    /// The document object model does not preserve aliases as a distinct node type, so each alias is expanded into a
    /// copy of the anchored subtree. Nesting anchors so that each level references the previous one several times makes
    /// the node count grow exponentially while the document grows linearly, which lets a very small payload exhaust
    /// memory. Only nodes produced by alias expansion count towards this limit; documents without aliases are never
    /// affected. <see cref="MaxDepth"/> does not limit this growth, which is mostly in breadth; it limits the depth of the
    /// copies separately.
    /// </para>
    /// <para>
    /// A node with a long text counts for one more node for each 256 characters of its value and its tag.
    /// </para>
    /// <para>
    /// The limit applies to a whole input: the documents of a stream, or all the <see cref="Nodes.YamlNode"/> values that
    /// the serializer reads from it.
    /// </para>
    /// <para>
    /// The serializer applies the same limit to the nodes a merge key replays when its value is an alias
    /// (<c>&lt;&lt;: *defaults</c>), as a merged mapping can itself merge other mappings. It converts the text of a scalar
    /// again for each alias, so an alias to a scalar counts too, but only for the 256-character parts of the scalar.
    /// </para>
    /// </remarks>
    /// <exception cref="ArgumentOutOfRangeException">Value is less than 0.</exception>
    public int MaxAliasExpansionNodeCount
    {
        get;
        init
        {
            ArgumentOutOfRangeException.ThrowIfNegative(value);
            field = value;
        }
    }

    /// <summary>Gets or sets the maximum length of the YAML input, in UTF-8 bytes.</summary>
    /// <remarks>
    /// <para>A value of <c>0</c>, the default, means no limit.</para>
    /// <para>
    /// The input is rejected with a <see cref="YamlException"/> as soon as more bytes are read, so the length of a stream
    /// does not have to be known before. A string, a <see cref="TextReader"/> or a UTF-16 stream is measured once
    /// converted to UTF-8.
    /// </para>
    /// </remarks>
    /// <exception cref="ArgumentOutOfRangeException">Value is less than 0.</exception>
    public long MaxInputLength
    {
        get;
        init
        {
            ArgumentOutOfRangeException.ThrowIfNegative(value);
            field = value;
        }
    }

    /// <summary>Gets or sets the maximum number of nodes of the YAML input: its scalars, aliases, mappings and sequences.</summary>
    /// <remarks>
    /// <para>A value of <c>0</c>, the default, means no limit.</para>
    /// <para>
    /// The keys of a mapping are nodes too, and the limit applies to all the documents of the input together. A node takes
    /// more memory than its text, so this bounds the memory of the result better than <see cref="MaxInputLength"/>. The
    /// nodes that aliases create are limited by <see cref="MaxAliasExpansionNodeCount"/>.
    /// </para>
    /// </remarks>
    /// <exception cref="ArgumentOutOfRangeException">Value is less than 0.</exception>
    public int MaxNodeCount
    {
        get;
        init
        {
            ArgumentOutOfRangeException.ThrowIfNegative(value);
            field = value;
        }
    }

    /// <summary>
    /// Gets or sets the maximum length of a tag of the YAML input, with the prefix of its <c>%TAG</c> directive, and of such a
    /// prefix, in UTF-8 bytes once the URI escapes are decoded.
    /// </summary>
    /// <remarks>
    /// <para>A value of <c>0</c> uses the default limit of 1024.</para>
    /// <para>
    /// A tag of a few characters can stand for a long one, with the prefix that a <c>%TAG</c> directive declares once: the
    /// limit bounds the memory that the tags of the nodes take.
    /// </para>
    /// </remarks>
    /// <exception cref="ArgumentOutOfRangeException">Value is less than 0.</exception>
    public int MaxTagLength
    {
        get;
        init
        {
            ArgumentOutOfRangeException.ThrowIfNegative(value);
            field = value;
        }
    }

    /// <summary>
    /// Gets or sets a metadata resolver used to retrieve <see cref="YamlTypeInfo"/> instances.
    /// </summary>
    /// <remarks>
    /// When this is a source-generated <see cref="Meziantou.Framework.Yaml.Serialization.YamlSerializerContext"/> and this options
    /// instance differs from the context's own options, generated metadata may be initialized for this options
    /// instance. Cache and reuse the resulting <see cref="YamlTypeInfo"/> for repeated operations with the same
    /// runtime converter set.
    /// </remarks>
    public IYamlTypeInfoResolver? TypeInfoResolver { get; init; }

    /// <summary>Gets the <see cref="YamlTypeInfo{T}"/> contract metadata resolved by this options instance.</summary>
    /// <typeparam name="T">The type to resolve metadata for.</typeparam>
    /// <returns>The metadata resolved for <typeparamref name="T"/>.</returns>
    /// <exception cref="InvalidOperationException">No metadata is available for <typeparamref name="T"/>.</exception>
    public YamlTypeInfo<T> GetTypeInfo<T>()
    {
        var typeInfo = YamlSerializer.ResolveTypeInfo(this, typeof(T));
        return AsGenericTypeInfo<T>(typeInfo);
    }

    /// <summary>Attempts to get the <see cref="YamlTypeInfo{T}"/> contract metadata resolved by this options instance.</summary>
    /// <typeparam name="T">The type to resolve metadata for.</typeparam>
    /// <param name="typeInfo">The metadata resolved for <typeparamref name="T"/>, when available.</param>
    /// <returns><see langword="true"/> when metadata is available for <typeparamref name="T"/>; otherwise <see langword="false"/>.</returns>
    public bool TryGetTypeInfo<T>([NotNullWhen(returnValue: true)] out YamlTypeInfo<T>? typeInfo)
    {
        var resolved = YamlSerializer.TryResolveTypeInfo(this, typeof(T));
        if (resolved is null)
        {
            typeInfo = null;
            return false;
        }

        typeInfo = AsGenericTypeInfo<T>(resolved);
        return true;
    }

    private static YamlTypeInfo<T> AsGenericTypeInfo<T>(YamlTypeInfo typeInfo)
    {
        return typeInfo as YamlTypeInfo<T> ?? new DelegatingYamlTypeInfo<T>(typeInfo);
    }

    internal int EffectiveMaxDepth => YamlDepthHelper.GetEffectiveMaxDepth(MaxDepth);

    /// <summary>Gets the limits of the reader of an input.</summary>
    internal Utf8YamlReaderOptions ReaderOptions => new()
    {
        MaxDepth = MaxDepth,
        MaxInputLength = MaxInputLength,
        MaxNodeCount = MaxNodeCount,
        MaxTagLength = MaxTagLength,
    };

    /// <summary>
    /// Gets the limits of the reader of a text that the library wrote, such as a buffered node: its layout, which can be longer
    /// than the one of the input it comes from, must not make it exceed the limits of the input.
    /// </summary>
    internal Utf8YamlReaderOptions WrittenTextReaderOptions => new() { MaxDepth = MaxDepth, MaxTagLength = int.MaxValue };

    internal const int DefaultMaxAliasExpansionNodeCount = 100_000;

    /// <summary>Gets the number of nodes that an alias to a text counts for, in addition to the one of its node: 1 for 256 characters.</summary>
    internal static int GetAliasExpansionTextCost(string? value, string? tag) => ((value?.Length ?? 0) + (tag?.Length ?? 0)) / 256;

    internal int EffectiveMaxAliasExpansionNodeCount => MaxAliasExpansionNodeCount == 0 ? DefaultMaxAliasExpansionNodeCount : MaxAliasExpansionNodeCount;

    internal static void ValidateSequenceItemStyle(YamlSequenceItemStyle value, string paramName)
    {
        if (value is not (YamlSequenceItemStyle.Default or YamlSequenceItemStyle.Expanded or YamlSequenceItemStyle.Compact))
        {
            throw new ArgumentOutOfRangeException(paramName, value, "The YAML sequence item style is not valid.");
        }
    }

    internal static void ValidateScalarStyle(ScalarStyle value, string paramName)
    {
        if (value is not (ScalarStyle.Any or ScalarStyle.Plain or ScalarStyle.SingleQuoted or ScalarStyle.DoubleQuoted or ScalarStyle.Literal or ScalarStyle.Folded))
        {
            throw new ArgumentOutOfRangeException(paramName, value, "The YAML scalar style is not valid.");
        }
    }
}
