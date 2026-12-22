using System.Collections.ObjectModel;
using System.Diagnostics.CodeAnalysis;
using Meziantou.Framework.Toml.Helpers;
using Meziantou.Framework.Toml.Serialization;
using Meziantou.Framework.Toml.Serialization.Internal;

namespace Meziantou.Framework.Toml;

/// <summary>
/// Configures the behavior of <see cref="TomlSerializer"/> operations.
/// </summary>
public sealed record TomlSerializerOptions
{
    private static readonly TomlConverter[] EmptyConverters = [];
    private static readonly ReadOnlyCollection<TomlConverter> EmptyConvertersReadOnly = Array.AsReadOnly(EmptyConverters);

    /// <summary>Gets a default options instance.</summary>
    public static TomlSerializerOptions Default { get; } = new();

    private ReadOnlyCollection<TomlConverter> _convertersReadOnly = EmptyConvertersReadOnly;

    /// <summary>Gets the custom converters.</summary>
    /// <remarks>Converters are evaluated in order and take precedence over built-in converters.</remarks>
    /// <exception cref="ArgumentNullException">Value is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException">A converter entry is <see langword="null"/>.</exception>
    public IReadOnlyList<TomlConverter> Converters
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

            var copy = new TomlConverter[value.Count];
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

    /// <summary>Gets or sets a metadata resolver used to retrieve <see cref="TomlTypeInfo"/> instances.</summary>
    public ITomlTypeInfoResolver? TypeInfoResolver { get; init; }

    /// <summary>Gets or sets an optional name for the TOML source.</summary>
    /// <remarks>
    /// This value is used to annotate <see cref="TomlException"/> messages with a source name
    /// (for example, a file path) when reporting errors.
    /// </remarks>
    public string? SourceName { get; init; }

    /// <summary>Gets or sets the policy used to convert CLR property names.</summary>
    public TomlNamingPolicy? PropertyNamingPolicy { get; init; }

    /// <summary>Gets or sets the policy used to convert dictionary keys during serialization.</summary>
    public TomlNamingPolicy? DictionaryKeyPolicy { get; init; }

    /// <summary>Gets or sets the preferred object creation handling for properties and fields during deserialization.</summary>
    /// <remarks>
    /// A member-level or type-level object creation handling attribute overrides this setting.
    /// The default behavior is <see cref="TomlObjectCreationHandling.Replace"/>.
    /// </remarks>
    /// <exception cref="ArgumentOutOfRangeException">Value is not a defined object creation handling.</exception>
    public TomlObjectCreationHandling PreferredObjectCreationHandling
    {
        get;
        init
        {
            if (value is not TomlObjectCreationHandling.Replace and not TomlObjectCreationHandling.Populate)
            {
                throw new ArgumentOutOfRangeException(nameof(value), value, "Preferred object creation handling must be Replace or Populate.");
            }

            field = value;
        }
    } = TomlObjectCreationHandling.Replace;

    /// <summary>Gets or sets a value indicating whether property name matching is case-insensitive.</summary>
    public bool PropertyNameCaseInsensitive { get; init; }

    /// <summary>Gets or sets a value indicating whether public fields are included during serialization and deserialization.</summary>
    /// <remarks>Fields annotated with <see cref="TomlIncludeAttribute"/> are always included.</remarks>
    public bool IncludeFields { get; init; }

    /// <summary>Gets or sets a value indicating whether read-only fields are ignored during serialization.</summary>
    public bool IgnoreReadOnlyFields { get; init; }

    /// <summary>Gets or sets a value indicating whether read-only properties are ignored during serialization.</summary>
    /// <remarks>A property with an <c>init</c> accessor is not read-only.</remarks>
    public bool IgnoreReadOnlyProperties { get; init; }

    /// <summary>Gets or sets a value indicating whether required constructor parameters must be present during deserialization.</summary>
    /// <remarks>
    /// When <see langword="false"/>, a missing constructor parameter without a default value receives the default value of its type.
    /// </remarks>
    public bool RespectRequiredConstructorParameters { get; init; } = true;

    /// <summary>Gets or sets a value indicating whether nullable annotations are enforced during serialization and deserialization.</summary>
    /// <remarks>
    /// When <see langword="true"/>, a <see langword="null"/> value in a member or constructor parameter declared as a non-nullable
    /// reference type throws a <see cref="TomlException"/>. The check applies before <see cref="DefaultIgnoreCondition"/>.
    /// </remarks>
    public bool RespectNullableAnnotations { get; init; } = true;

    /// <summary>Gets or sets how unmapped TOML keys are handled during object deserialization.</summary>
    /// <remarks>
    /// A type-level <see cref="TomlUnmappedMemberHandlingAttribute"/> overrides this setting. Extension data members still
    /// capture unmapped keys when present.
    /// </remarks>
    /// <exception cref="ArgumentOutOfRangeException">Value is not a defined <see cref="TomlUnmappedMemberHandling"/>.</exception>
    public TomlUnmappedMemberHandling UnmappedMemberHandling
    {
        get;
        init
        {
            if (!Enum.IsDefined(value))
            {
                throw new ArgumentOutOfRangeException(nameof(value), value, $"The value is not a defined {nameof(TomlUnmappedMemberHandling)}.");
            }

            field = value;
        }
    } = TomlUnmappedMemberHandling.Skip;

    /// <summary>Gets or sets the maximum allowed nesting depth for TOML tables and arrays during serialization and deserialization.</summary>
    /// <remarks>
    /// A value of <c>0</c> uses the default limit of 64. There is no upper limit: a document nested deeper than the stack of
    /// the current thread allows throws a <see cref="TomlException"/> instead of overflowing the stack.
    /// </remarks>
    /// <exception cref="ArgumentOutOfRangeException">Value is less than 0.</exception>
    public int MaxDepth
    {
        get;
        init
        {
            if (value < 0)
            {
                throw new ArgumentOutOfRangeException(nameof(value), value, "Max depth must be greater than or equal to 0.");
            }

            field = value;
        }
    }

    /// <summary>Gets or sets the maximum length of the TOML input that <see cref="TomlSerializer"/> reads.</summary>
    /// <remarks>
    /// The length is a number of characters for a <see cref="string"/> or a <see cref="System.IO.TextReader"/>, and a number of
    /// bytes for a <see cref="System.IO.Stream"/>, which is read no further than the limit. Longer input throws a
    /// <see cref="TomlException"/>. A value of <c>0</c>, the default, means no limit.
    /// <para>
    /// Reading a document takes pooled memory for each key and value: about 10 times the length of a usual input, and up to 200
    /// times when the keys and values are very short.
    /// </para>
    /// </remarks>
    /// <exception cref="ArgumentOutOfRangeException">Value is less than 0.</exception>
    public int MaxInputLength
    {
        get;
        init
        {
            if (value < 0)
            {
                throw new ArgumentOutOfRangeException(nameof(value), value, "Max input length must be greater than or equal to 0.");
            }

            field = value;
        }
    }

    /// <summary>Gets or sets the default ignore condition for null/default values.</summary>
    /// <remarks>
    /// The default is <see cref="TomlIgnoreCondition.WhenWritingNull"/>, because TOML has no representation for <see langword="null"/>.
    /// Like System.Text.Json, only <see cref="TomlIgnoreCondition.Never"/>, <see cref="TomlIgnoreCondition.WhenWritingNull"/>,
    /// and <see cref="TomlIgnoreCondition.WhenWritingDefault"/> are allowed; use <see cref="Serialization.TomlIgnoreAttribute"/> to
    /// ignore a member always or in one direction.
    /// </remarks>
    /// <exception cref="ArgumentOutOfRangeException">Value is another <see cref="TomlIgnoreCondition"/>.</exception>
    public TomlIgnoreCondition DefaultIgnoreCondition
    {
        get;
        init
        {
            if (value is not (TomlIgnoreCondition.Never or TomlIgnoreCondition.WhenWritingNull or TomlIgnoreCondition.WhenWritingDefault))
            {
                throw new ArgumentOutOfRangeException(nameof(value), value, "DefaultIgnoreCondition must be Never, WhenWritingNull, or WhenWritingDefault.");
            }

            field = value;
        }
    } = TomlIgnoreCondition.WhenWritingNull;

    /// <summary>Gets or sets behavior when duplicate keys are encountered while reading.</summary>
    /// <exception cref="ArgumentOutOfRangeException">Value is not a defined <see cref="TomlDuplicateKeyHandling"/>.</exception>
    public TomlDuplicateKeyHandling DuplicateKeyHandling
    {
        get;
        init
        {
            if (!Enum.IsDefined(value))
            {
                throw new ArgumentOutOfRangeException(nameof(value), value, $"The value is not a defined {nameof(TomlDuplicateKeyHandling)}.");
            }

            field = value;
        }
    } = TomlDuplicateKeyHandling.Error;

    /// <summary>
    /// Gets or sets member ordering behavior for emitted tables. The default, <see cref="TomlMappingOrderPolicy.OrderThenDeclaration"/>,
    /// honors <see cref="Serialization.TomlPropertyOrderAttribute"/>.
    /// </summary>
    /// <exception cref="ArgumentOutOfRangeException">Value is not a defined <see cref="TomlMappingOrderPolicy"/>.</exception>
    public TomlMappingOrderPolicy MappingOrder
    {
        get;
        init
        {
            if (!Enum.IsDefined(value))
            {
                throw new ArgumentOutOfRangeException(nameof(value), value, $"The value is not a defined {nameof(TomlMappingOrderPolicy)}.");
            }

            field = value;
        }
    } = TomlMappingOrderPolicy.OrderThenDeclaration;

    /// <summary>Gets or sets how member names and dictionary keys containing '.' are written. Reading is not affected.</summary>
    /// <exception cref="ArgumentOutOfRangeException">Value is not a defined <see cref="TomlDottedKeyHandling"/>.</exception>
    public TomlDottedKeyHandling DottedKeyHandling
    {
        get;
        init
        {
            if (!Enum.IsDefined(value))
            {
                throw new ArgumentOutOfRangeException(nameof(value), value, $"The value is not a defined {nameof(TomlDottedKeyHandling)}.");
            }

            field = value;
        }
    } = TomlDottedKeyHandling.Literal;

    /// <summary>Gets polymorphism options.</summary>
    /// <remarks>
    /// <see cref="TomlPolymorphismOptions"/> is immutable: its <see cref="TomlPolymorphismOptions.DerivedTypeMappings"/> are
    /// copied when assigned, so options that are already in use cannot change.
    /// </remarks>
    /// <exception cref="ArgumentNullException">Value is <see langword="null"/>.</exception>
    public TomlPolymorphismOptions PolymorphismOptions
    {
        get;
        init => field = value ?? throw new ArgumentNullException(nameof(value));
    } = new();

    /// <summary>Gets or sets a value indicating whether nested tables are indented.</summary>
    /// <remarks>
    /// The header of a table and its key/value pairs are indented by <see cref="IndentSize"/> spaces for each table they are
    /// nested in: <c>[a]</c> is not indented, and <c>[a.b]</c> is indented once, even when the header of <c>a</c> is not
    /// written because <c>a</c> has no key of its own. The default is <see langword="false"/>.
    /// </remarks>
    public bool WriteIndented { get; init; }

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

    /// <summary>Gets or sets the newline kind used by the writer.</summary>
    /// <exception cref="ArgumentOutOfRangeException">Value is not a defined <see cref="TomlNewLineKind"/>.</exception>
    public TomlNewLineKind NewLine
    {
        get;
        init
        {
            if (!Enum.IsDefined(value))
            {
                throw new ArgumentOutOfRangeException(nameof(value), value, $"The value is not a defined {nameof(TomlNewLineKind)}.");
            }

            field = value;
        }
    } = TomlNewLineKind.Lf;

    /// <summary>Gets or sets behavior for scalar/array roots that do not naturally map to a TOML document.</summary>
    /// <exception cref="ArgumentOutOfRangeException">Value is not a defined <see cref="TomlRootValueHandling"/>.</exception>
    public TomlRootValueHandling RootValueHandling
    {
        get;
        init
        {
            if (!Enum.IsDefined(value))
            {
                throw new ArgumentOutOfRangeException(nameof(value), value, $"The value is not a defined {nameof(TomlRootValueHandling)}.");
            }

            field = value;
        }
    } = TomlRootValueHandling.Error;

    /// <summary>
    /// Gets the root key name used when <see cref="RootValueHandling"/> is <see cref="TomlRootValueHandling.WrapInRootKey"/>.
    /// </summary>
    /// <exception cref="ArgumentNullException">Value is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException">Value is not a valid key name.</exception>
    public string RootValueKeyName
    {
        get;
        init
        {
            ArgumentNullException.ThrowIfNull(value);
            if (!TomlKeyValidation.IsValidKeyName(value))
            {
                throw new ArgumentException("Root value key name must be non-empty and contain valid Unicode characters.", nameof(value));
            }

            field = value;
        }
    } = "value";

    /// <summary>Gets string style preferences for serialization.</summary>
    /// <exception cref="ArgumentNullException">Value is <see langword="null"/>.</exception>
    public TomlStringStylePreferences StringStylePreferences
    {
        get;
        init => field = value ?? throw new ArgumentNullException(nameof(value));
    } = new();

    /// <summary>Gets or sets inline table emission policy.</summary>
    /// <exception cref="ArgumentOutOfRangeException">Value is not a defined <see cref="TomlInlineTablePolicy"/>.</exception>
    public TomlInlineTablePolicy InlineTablePolicy
    {
        get;
        init
        {
            if (!Enum.IsDefined(value))
            {
                throw new ArgumentOutOfRangeException(nameof(value), value, $"The value is not a defined {nameof(TomlInlineTablePolicy)}.");
            }

            field = value;
        }
    } = TomlInlineTablePolicy.Never;

    /// <summary>Gets or sets array-of-table emission style.</summary>
    /// <exception cref="ArgumentOutOfRangeException">Value is not a defined <see cref="TomlTableArrayStyle"/>.</exception>
    public TomlTableArrayStyle TableArrayStyle
    {
        get;
        init
        {
            if (!Enum.IsDefined(value))
            {
                throw new ArgumentOutOfRangeException(nameof(value), value, $"The value is not a defined {nameof(TomlTableArrayStyle)}.");
            }

            field = value;
        }
    } = TomlTableArrayStyle.Headers;

    /// <summary>Gets or sets an optional metadata store used to capture or apply TOML trivia/comment metadata.</summary>
    public ITomlMetadataStore? MetadataStore { get; init; }

    /// <summary>Gets the <see cref="TomlTypeInfo{T}"/> contract metadata resolved by this options instance.</summary>
    /// <typeparam name="T">The type to resolve metadata for.</typeparam>
    /// <returns>The metadata resolved for <typeparamref name="T"/>.</returns>
    /// <exception cref="TomlException">No metadata is available for <typeparamref name="T"/>.</exception>
    [RequiresUnreferencedCode(TomlTypeInfoResolverPipeline.ReflectionBasedSerializationMessage)]
    [RequiresDynamicCode(TomlTypeInfoResolverPipeline.ReflectionBasedSerializationMessage)]
    public TomlTypeInfo<T> GetTypeInfo<T>()
    {
        var typeInfo = TomlTypeInfoResolverPipeline.Resolve(this, typeof(T));
        return AsGenericTypeInfo<T>(typeInfo);
    }

    /// <summary>Attempts to get the <see cref="TomlTypeInfo{T}"/> contract metadata resolved by this options instance.</summary>
    /// <typeparam name="T">The type to resolve metadata for.</typeparam>
    /// <param name="typeInfo">The metadata resolved for <typeparamref name="T"/>, when available.</param>
    /// <returns><see langword="true"/> when metadata is available for <typeparamref name="T"/>; otherwise <see langword="false"/>.</returns>
    [RequiresUnreferencedCode(TomlTypeInfoResolverPipeline.ReflectionBasedSerializationMessage)]
    [RequiresDynamicCode(TomlTypeInfoResolverPipeline.ReflectionBasedSerializationMessage)]
    public bool TryGetTypeInfo<T>([NotNullWhen(returnValue: true)] out TomlTypeInfo<T>? typeInfo)
    {
        var resolved = TomlTypeInfoResolverPipeline.TryResolve(this, typeof(T));
        if (resolved is null)
        {
            typeInfo = null;
            return false;
        }

        typeInfo = AsGenericTypeInfo<T>(resolved);
        return true;
    }

    private static TomlTypeInfo<T> AsGenericTypeInfo<T>(TomlTypeInfo typeInfo)
    {
        return typeInfo as TomlTypeInfo<T> ?? new DelegatingTomlTypeInfo<T>(typeInfo);
    }

    internal TomlDocumentOptions GetDocumentOptions() => new()
    {
        MaxDepth = MaxDepth,
        DuplicateKeyHandling = DuplicateKeyHandling,
        SourceName = SourceName,
    };
}
