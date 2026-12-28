using System.Collections;
using System.Collections.Concurrent;
using System.Collections.Frozen;
using System.Collections.Immutable;
using System.Reflection;
using System.Runtime.CompilerServices;
using Meziantou.Framework.Yaml.Serialization.Converters;

namespace Meziantou.Framework.Yaml.Serialization;

/// <summary>
/// Shared base class for <see cref="YamlReader"/> and <see cref="YamlWriter"/>.
/// </summary>
/// <remarks>
/// This type centralizes option access and caches frequently computed values (naming policy conversions and converter resolution)
/// to reduce repeated runtime work during serialization and deserialization.
/// </remarks>
public abstract class YamlReaderWriterBase
{
    // The caches are shared by every reader and writer created from the same options instance, which is immutable
    // once constructed. Reusing them keeps the contract a converter builds by reflection alive across calls instead
    // of rebuilding it for every serializer call. The cache cannot be a field of YamlSerializerOptions: it is a
    // record, so a 'with' expression would copy the reference and hand the derived options a cache built for a
    // different configuration.
    private static readonly ConditionalWeakTable<YamlSerializerOptions, ConverterCache> SharedConverterCaches = new();

    private readonly StringComparer _propertyNameComparer;
    private readonly ConverterCache _converterCache;
    private Dictionary<string, string>? _propertyNameCache;
    private Dictionary<string, string>? _dictionaryKeyCache;

    /// <summary>
    /// Initializes a new instance of the <see cref="YamlReaderWriterBase"/> class.
    /// </summary>
    /// <param name="options">The options associated with this reader or writer.</param>
    /// <exception cref="ArgumentNullException"><paramref name="options"/> is <see langword="null"/>.</exception>
    protected YamlReaderWriterBase(YamlSerializerOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        Options = options;
        _propertyNameComparer = options.PropertyNameCaseInsensitive ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;
        _converterCache = SharedConverterCaches.GetValue(options, static _ => new ConverterCache());
    }

    /// <summary>Gets the options associated with this reader or writer instance.</summary>
    public YamlSerializerOptions Options { get; }

    internal StringComparer PropertyNameComparer => _propertyNameComparer;

    /// <summary>
    /// Converts a CLR member name into a YAML member name using <see cref="YamlSerializerOptions.PropertyNamingPolicy"/>.
    /// </summary>
    /// <param name="name">The CLR member name.</param>
    /// <returns>The converted YAML member name.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="name"/> is <see langword="null"/>.</exception>
    public string ConvertName(string name)
    {
        ArgumentNullException.ThrowIfNull(name);
        var policy = Options.PropertyNamingPolicy;
        if (policy is null || name.Length == 0)
        {
            return name;
        }

        _propertyNameCache ??= new Dictionary<string, string>(StringComparer.Ordinal);
        if (_propertyNameCache.TryGetValue(name, out var cached))
        {
            return cached;
        }

        var converted = policy.ConvertName(name);
        _propertyNameCache[name] = converted;
        return converted;
    }

    /// <summary>
    /// Converts a dictionary key into a YAML key using <see cref="YamlSerializerOptions.DictionaryKeyPolicy"/>.
    /// </summary>
    /// <param name="key">The dictionary key.</param>
    /// <returns>The converted YAML key.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="key"/> is <see langword="null"/>.</exception>
    public string ConvertDictionaryKey(string key)
    {
        ArgumentNullException.ThrowIfNull(key);
        var policy = Options.DictionaryKeyPolicy;
        if (policy is null || key.Length == 0)
        {
            return key;
        }

        _dictionaryKeyCache ??= new Dictionary<string, string>(StringComparer.Ordinal);
        if (_dictionaryKeyCache.TryGetValue(key, out var cached))
        {
            return cached;
        }

        var converted = policy.ConvertName(key);
        _dictionaryKeyCache[key] = converted;
        return converted;
    }

    /// <summary>
    /// Gets a converter that can handle <paramref name="typeToConvert"/>.
    /// </summary>
    /// <param name="typeToConvert">The CLR type to resolve.</param>
    /// <returns>The converter for <paramref name="typeToConvert"/>.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="typeToConvert"/> is <see langword="null"/>.</exception>
    /// <exception cref="NotSupportedException">No converter can handle <paramref name="typeToConvert"/>.</exception>
    public YamlConverter GetConverter(Type typeToConvert)
    {
        ArgumentNullException.ThrowIfNull(typeToConvert);

        if (_converterCache.Converters.TryGetValue(typeToConvert, out var cached))
        {
            return cached;
        }

        var attributeConverter = CreateConverterFromAttribute(typeToConvert);
        if (attributeConverter is not null)
        {
            return _converterCache.Converters.GetOrAdd(typeToConvert, attributeConverter);
        }

        if (TryGetCustomConverter(typeToConvert, out var custom) && custom is not null)
        {
            return _converterCache.Converters.GetOrAdd(typeToConvert, custom);
        }

        var created = YamlBuiltInConverters.CreateBuiltInConverter(typeToConvert, out var contractKind);
        if (created is null && contractKind is not YamlBuiltInConverters.ContractKind.None)
        {
            created = CreateContractConverter(typeToConvert, contractKind);
        }

        if (created is null)
        {
            throw new NotSupportedException($"No YAML converter is registered for '{typeToConvert}'.");
        }

        return _converterCache.Converters.GetOrAdd(typeToConvert, created);
    }

    // An object or a union is converted with the metadata of the context, when it has some for the type, or with the
    // reflection-based converters. The latter are only reachable when reflection is enabled, so the trimmer removes them
    // when the feature switch is disabled.
    private YamlConverter CreateContractConverter(Type typeToConvert, YamlBuiltInConverters.ContractKind contractKind)
    {
        var reflectionConverter = YamlSerializer.IsReflectionEnabledByDefault
            ? YamlBuiltInConverters.CreateReflectionConverter(typeToConvert, contractKind)
            : null;

        if (Options.TypeInfoResolver is YamlSerializerContext context && context.GetTypeInfo(typeToConvert, Options) is { } typeInfo)
        {
            return new YamlTypeInfoConverter(typeInfo, reflectionConverter);
        }

        if (reflectionConverter is not null)
        {
            return reflectionConverter;
        }

        throw new NotSupportedException(
            $"Reflection serialization is disabled and no metadata was found for '{typeToConvert}'. " +
            $"Add the type to the {nameof(YamlSerializerContext)} of {nameof(YamlSerializerOptions)}.{nameof(YamlSerializerOptions.TypeInfoResolver)} " +
            $"or enable the '{YamlSerializerFeatureSwitches.ReflectionSwitchName}' AppContext switch.");
    }

    private YamlConverter? CreateConverterFromAttribute(Type typeToConvert)
    {
        var attribute = typeToConvert.GetCustomAttribute<YamlConverterAttribute>(inherit: false);
        if (attribute is null)
        {
            return null;
        }

        var converterType = YamlConverterAttributeHelper.ResolveConverterType(attribute.ConverterType, typeToConvert);
        if (!typeof(YamlConverter).IsAssignableFrom(converterType))
        {
            throw new NotSupportedException($"Converter type '{converterType}' must derive from '{typeof(YamlConverter)}'.");
        }

        var converter = (YamlConverter)Activator.CreateInstance(converterType)!;
        if (converter is YamlConverterFactory factory)
        {
            var created = factory.CreateConverter(typeToConvert, Options);
            if (created is null || !created.CanConvert(typeToConvert))
            {
                throw new InvalidOperationException($"Converter factory '{factory.GetType()}' returned an invalid converter for '{typeToConvert}'.");
            }

            return created;
        }

        if (!converter.CanConvert(typeToConvert))
        {
            throw new NotSupportedException($"Converter '{converterType}' cannot handle '{typeToConvert}'.");
        }

        return converter;
    }

    /// <summary>
    /// Attempts to resolve a custom converter for <paramref name="typeToConvert"/> from <see cref="YamlSerializerOptions.Converters"/>.
    /// </summary>
    /// <param name="typeToConvert">The CLR type to resolve.</param>
    /// <param name="converter">When successful, receives the converter instance.</param>
    /// <returns><see langword="true"/> when a custom converter was resolved; otherwise <see langword="false"/>.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="typeToConvert"/> is <see langword="null"/>.</exception>
    /// <exception cref="InvalidOperationException">
    /// A converter factory returned <see langword="null"/> or returned a converter that does not handle <paramref name="typeToConvert"/>.
    /// </exception>
    public bool TryGetCustomConverter(Type typeToConvert, out YamlConverter? converter)
    {
        ArgumentNullException.ThrowIfNull(typeToConvert);

        if (Options.Converters.Count == 0)
        {
            converter = null;
            return false;
        }

        if (_converterCache.CustomConverters.TryGetValue(typeToConvert, out converter))
        {
            return converter is not null;
        }

        // Search user-provided converters first (same precedence rule as System.Text.Json).
        for (var i = 0; i < Options.Converters.Count; i++)
        {
            var candidate = Options.Converters[i];
            if (candidate is null)
            {
                continue;
            }

            if (candidate is YamlConverterFactory factory)
            {
                if (!factory.CanConvert(typeToConvert))
                {
                    continue;
                }

                var created = factory.CreateConverter(typeToConvert, Options);
                if (created is null || !created.CanConvert(typeToConvert))
                {
                    throw new InvalidOperationException($"Converter factory '{factory.GetType()}' returned an invalid converter for '{typeToConvert}'.");
                }

                converter = _converterCache.CustomConverters.GetOrAdd(typeToConvert, created);
                return true;
            }

            if (candidate.CanConvert(typeToConvert))
            {
                converter = _converterCache.CustomConverters.GetOrAdd(typeToConvert, candidate);
                return true;
            }
        }

        converter = null;
        _converterCache.CustomConverters.GetOrAdd(typeToConvert, null);
        return false;
    }

    private sealed class ConverterCache
    {
        public YamlTypeCache<YamlConverter> Converters { get; } = new();

        public YamlTypeCache<YamlConverter?> CustomConverters { get; } = new();
    }

    internal static class YamlBuiltInConverters
    {
        /// <summary>The kind of the types converted with a contract: their members or the cases of a union.</summary>
        internal enum ContractKind
        {
            None,
            Object,
            Union,
            FSharpUnion,
        }

        /// <summary>Gets the converter of a type, which is a reflection-based one for an object or a union only when reflection is enabled.</summary>
        public static YamlConverter? CreateConverter(Type typeToConvert)
        {
            var converter = CreateBuiltInConverter(typeToConvert, out var contractKind);
            if (converter is null && contractKind is not ContractKind.None && YamlSerializer.IsReflectionEnabledByDefault)
            {
                converter = CreateReflectionConverter(typeToConvert, contractKind);
            }

            return converter;
        }

        [UnconditionalSuppressMessage(
            "AOT",
            "IL3050",
            Justification = "Only called when reflection-based serialization is enabled, which the trimmer removes when the feature switch is disabled.")]
        public static YamlConverter CreateReflectionConverter(Type typeToConvert, ContractKind contractKind)
        {
            var converterType = contractKind switch
            {
                ContractKind.Union => typeof(YamlCSharpUnionConverter<>).MakeGenericType(typeToConvert),
                ContractKind.FSharpUnion => typeof(YamlFSharpUnionConverter<>).MakeGenericType(typeToConvert),
                _ => typeof(YamlObjectConverter<>).MakeGenericType(typeToConvert),
            };

            return (YamlConverter)Activator.CreateInstance(converterType)!;
        }

        /// <summary>
        /// Gets the converter of a type that is not converted with a contract. For an object or a union, returns
        /// <see langword="null"/> and sets <paramref name="contractKind"/>.
        /// </summary>
        [UnconditionalSuppressMessage(
            "AOT",
            "IL3050",
            Justification = "This code path is only used by reflection-based serialization. NativeAOT/trimming scenarios should use source-generated metadata.")]
        [UnconditionalSuppressMessage(
            "Trimming",
            "IL2071",
            Justification = "This code path is only used by reflection-based serialization. NativeAOT/trimming scenarios should use source-generated metadata.")]
        [UnconditionalSuppressMessage(
            "Trimming",
            "IL2067",
            Justification = "This code path is only used by reflection-based serialization. NativeAOT/trimming scenarios should use source-generated metadata.")]
        public static YamlConverter? CreateBuiltInConverter(Type typeToConvert, out ContractKind contractKind)
        {
            contractKind = ContractKind.None;
            if (typeToConvert == typeof(string))
            {
                return YamlStringConverter.Instance;
            }

            if (typeToConvert == typeof(bool))
            {
                return YamlBooleanConverter.Instance;
            }

            if (typeToConvert == typeof(byte))
            {
                return YamlByteConverter.Instance;
            }

            if (typeToConvert == typeof(sbyte))
            {
                return YamlSByteConverter.Instance;
            }

            if (typeToConvert == typeof(short))
            {
                return YamlInt16Converter.Instance;
            }

            if (typeToConvert == typeof(ushort))
            {
                return YamlUInt16Converter.Instance;
            }

            if (typeToConvert == typeof(int))
            {
                return YamlInt32Converter.Instance;
            }

            if (typeToConvert == typeof(uint))
            {
                return YamlUInt32Converter.Instance;
            }

            if (typeToConvert == typeof(long))
            {
                return YamlInt64Converter.Instance;
            }

            if (typeToConvert == typeof(ulong))
            {
                return YamlUInt64Converter.Instance;
            }

            if (typeToConvert == typeof(double))
            {
                return YamlDoubleConverter.Instance;
            }

            if (typeToConvert == typeof(float))
            {
                return YamlSingleConverter.Instance;
            }

            if (typeToConvert == typeof(decimal))
            {
                return YamlDecimalConverter.Instance;
            }

            if (typeToConvert == typeof(char))
            {
                return YamlCharConverter.Instance;
            }

            if (typeToConvert == typeof(DateTime))
            {
                return YamlDateTimeConverter.Instance;
            }

            if (typeToConvert == typeof(DateTimeOffset))
            {
                return YamlDateTimeOffsetConverter.Instance;
            }

            if (typeToConvert == typeof(Guid))
            {
                return YamlGuidConverter.Instance;
            }

            if (typeToConvert == typeof(TimeSpan))
            {
                return YamlTimeSpanConverter.Instance;
            }

            if (typeToConvert == typeof(Uri))
            {
                return YamlUriConverter.Instance;
            }

            if (typeToConvert == typeof(CultureInfo))
            {
                return YamlCultureInfoConverter.Instance;
            }

            if (typeToConvert == typeof(DateOnly))
            {
                return YamlDateOnlyConverter.Instance;
            }

            if (typeToConvert == typeof(TimeOnly))
            {
                return YamlTimeOnlyConverter.Instance;
            }

            if (typeToConvert == typeof(Half))
            {
                return YamlHalfConverter.Instance;
            }

            if (typeToConvert == typeof(Int128))
            {
                return YamlInt128Converter.Instance;
            }

            if (typeToConvert == typeof(UInt128))
            {
                return YamlUInt128Converter.Instance;
            }

#if NET11_0_OR_GREATER
            if (typeToConvert == typeof(BFloat16))
            {
                return YamlBFloat16Converter.Instance;
            }

            if (typeToConvert == typeof(Decimal32))
            {
                return YamlDecimal32Converter.Instance;
            }

            if (typeToConvert == typeof(Decimal64))
            {
                return YamlDecimal64Converter.Instance;
            }

            if (typeToConvert == typeof(Decimal128))
            {
                return YamlDecimal128Converter.Instance;
            }
#endif

            if (typeToConvert == typeof(System.Numerics.BigInteger))
            {
                return YamlBigIntegerConverter.Instance;
            }

            if (typeToConvert == typeof(System.Numerics.Complex))
            {
                return YamlComplexConverter.Instance;
            }

            if (typeToConvert == typeof(System.Version))
            {
                return YamlVersionConverter.Instance;
            }

            if (typeToConvert == typeof(System.Text.Rune))
            {
                return YamlRuneConverter.Instance;
            }

            if (typeToConvert == typeof(nint))
            {
                return YamlIntPtrConverter.Instance;
            }

            if (typeToConvert == typeof(nuint))
            {
                return YamlUIntPtrConverter.Instance;
            }

            if (typeToConvert == typeof(object))
            {
                return YamlUntypedObjectConverter.Instance;
            }

            if (typeToConvert == typeof(object[]))
            {
                return YamlObjectArrayConverter.Instance;
            }

            if (typeToConvert == typeof(List<object>))
            {
                return YamlListObjectConverter.Instance;
            }

            if (typeToConvert == typeof(Dictionary<string, object>))
            {
                return YamlDictionaryObjectConverter.Instance;
            }

            if (typeof(Nodes.YamlNode).IsAssignableFrom(typeToConvert))
            {
                return YamlModelNodeConverter.Instance;
            }

            if (YamlCSharpUnionConverter<object>.CanConvertUnionType(typeToConvert))
            {
                contractKind = ContractKind.Union;
                return null;
            }

            if (YamlFSharpTypes.IsOption(typeToConvert))
            {
                var converterType = typeof(YamlFSharpOptionConverter<,>).MakeGenericType(typeToConvert, typeToConvert.GetGenericArguments()[0]);
                return (YamlConverter)Activator.CreateInstance(converterType, BindingFlags.DoNotWrapExceptions, binder: null, args: null, culture: null)!;
            }

            if (YamlFSharpTypes.GetListFactory(typeToConvert) is { } listFactory)
            {
                var converterType = typeof(YamlReadOnlyCollectionConverter<,>).MakeGenericType(typeToConvert, typeToConvert.GetGenericArguments()[0]);
                return (YamlConverter)Activator.CreateInstance(converterType, listFactory)!;
            }

            if (YamlFSharpTypes.IsUnion(typeToConvert, out _, out var isPrivateUnion))
            {
                if (isPrivateUnion)
                    throw new NotSupportedException($"Type '{typeToConvert}' is not supported: the cases of this F# union are not public. Use a custom converter.");

                contractKind = ContractKind.FSharpUnion;
                return null;
            }

            var underlyingNullable = Nullable.GetUnderlyingType(typeToConvert);
            if (underlyingNullable is not null)
            {
                var converterType = typeof(YamlNullableConverter<>).MakeGenericType(underlyingNullable);
                return (YamlConverter)Activator.CreateInstance(converterType)!;
            }

            if (typeToConvert.IsEnum)
            {
                var converterType = typeof(YamlEnumConverter<>).MakeGenericType(typeToConvert);
                return (YamlConverter)Activator.CreateInstance(converterType)!;
            }

            if (typeToConvert.IsArray && !typeToConvert.IsSZArray)
            {
                throw new NotSupportedException($"Multi-dimensional array type '{typeToConvert}' is not supported. Use a jagged array instead.");
            }

            if (typeToConvert.IsArray)
            {
                var elementType = typeToConvert.GetElementType()!;
                var converterType = typeof(YamlArrayConverter<>).MakeGenericType(elementType);
                return (YamlConverter)Activator.CreateInstance(converterType)!;
            }

            if (typeToConvert.IsGenericType)
            {
                var definition = typeToConvert.GetGenericTypeDefinition();
                var args = typeToConvert.GetGenericArguments();

                if (definition == typeof(List<>))
                {
                    if (args[0] == typeof(object))
                    {
                        return YamlListObjectConverter.Instance;
                    }

                    var converterType = typeof(YamlListConverter<>).MakeGenericType(args[0]);
                    return (YamlConverter)Activator.CreateInstance(converterType)!;
                }

                if (definition == typeof(Dictionary<,>) && args[0] == typeof(string))
                {
                    if (args[1] == typeof(object))
                    {
                        return YamlDictionaryObjectConverter.Instance;
                    }

                    var converterType = typeof(YamlDictionaryConverter<>).MakeGenericType(args[1]);
                    return (YamlConverter)Activator.CreateInstance(converterType)!;
                }

                if (definition == typeof(Dictionary<,>))
                {
                    var converterType = typeof(YamlDictionaryConverter<,>).MakeGenericType(args[0], args[1]);
                    return (YamlConverter)Activator.CreateInstance(converterType)!;
                }

                if (definition == typeof(OrderedDictionary<,>) && args[0] == typeof(string))
                {
                    var converterType = typeof(YamlOrderedDictionaryConverter<>).MakeGenericType(args[1]);
                    return (YamlConverter)Activator.CreateInstance(converterType)!;
                }

                if (definition == typeof(OrderedDictionary<,>))
                {
                    var converterType = typeof(YamlOrderedDictionaryConverter<,>).MakeGenericType(args[0], args[1]);
                    return (YamlConverter)Activator.CreateInstance(converterType)!;
                }

                if (definition == typeof(IDictionary<,>) && args[0] == typeof(string))
                {
                    var converterType = typeof(YamlIDictionaryConverter<>).MakeGenericType(args[1]);
                    return (YamlConverter)Activator.CreateInstance(converterType)!;
                }

                if (definition == typeof(IDictionary<,>))
                {
                    var converterType = typeof(YamlIDictionaryConverter<,>).MakeGenericType(args[0], args[1]);
                    return (YamlConverter)Activator.CreateInstance(converterType)!;
                }

                if (definition == typeof(IReadOnlyDictionary<,>) && args[0] == typeof(string))
                {
                    var converterType = typeof(YamlIReadOnlyDictionaryConverter<>).MakeGenericType(args[1]);
                    return (YamlConverter)Activator.CreateInstance(converterType)!;
                }

                if (definition == typeof(IReadOnlyDictionary<,>))
                {
                    var converterType = typeof(YamlIReadOnlyDictionaryConverter<,>).MakeGenericType(args[0], args[1]);
                    return (YamlConverter)Activator.CreateInstance(converterType)!;
                }

                if (definition == typeof(HashSet<>))
                {
                    var converterType = typeof(YamlHashSetConverter<>).MakeGenericType(args[0]);
                    return (YamlConverter)Activator.CreateInstance(converterType)!;
                }

                if (definition == typeof(ISet<>))
                {
                    var converterType = typeof(YamlISetConverter<>).MakeGenericType(args[0]);
                    return (YamlConverter)Activator.CreateInstance(converterType)!;
                }

                if (definition == typeof(IReadOnlySet<>))
                {
                    var converterType = typeof(YamlIReadOnlySetConverter<>).MakeGenericType(args[0]);
                    return (YamlConverter)Activator.CreateInstance(converterType)!;
                }

                if (definition == typeof(IList<>))
                {
                    var converterType = typeof(YamlIListConverter<>).MakeGenericType(args[0]);
                    return (YamlConverter)Activator.CreateInstance(converterType)!;
                }

                if (definition == typeof(ICollection<>))
                {
                    var converterType = typeof(YamlICollectionConverter<>).MakeGenericType(args[0]);
                    return (YamlConverter)Activator.CreateInstance(converterType)!;
                }

                if (definition == typeof(IReadOnlyList<>))
                {
                    var converterType = typeof(YamlIReadOnlyListConverter<>).MakeGenericType(args[0]);
                    return (YamlConverter)Activator.CreateInstance(converterType)!;
                }

                if (definition == typeof(IReadOnlyCollection<>))
                {
                    var converterType = typeof(YamlIReadOnlyCollectionConverter<>).MakeGenericType(args[0]);
                    return (YamlConverter)Activator.CreateInstance(converterType)!;
                }

                if (definition == typeof(ImmutableArray<>))
                {
                    var converterType = typeof(YamlImmutableArrayConverter<>).MakeGenericType(args[0]);
                    return (YamlConverter)Activator.CreateInstance(converterType)!;
                }

                if (definition == typeof(ImmutableList<>))
                {
                    var converterType = typeof(YamlImmutableListConverter<>).MakeGenericType(args[0]);
                    return (YamlConverter)Activator.CreateInstance(converterType)!;
                }

                if (definition == typeof(ImmutableHashSet<>))
                {
                    var converterType = typeof(YamlImmutableHashSetConverter<>).MakeGenericType(args[0]);
                    return (YamlConverter)Activator.CreateInstance(converterType)!;
                }

                if (definition == typeof(IEnumerable<>))
                {
                    var converterType = typeof(YamlEnumerableConverter<>).MakeGenericType(args[0]);
                    return (YamlConverter)Activator.CreateInstance(converterType)!;
                }

                if (definition == typeof(Queue<>))
                {
                    var converterType = typeof(YamlQueueConverter<>).MakeGenericType(args[0]);
                    return (YamlConverter)Activator.CreateInstance(converterType)!;
                }

                if (definition == typeof(Stack<>))
                {
                    var converterType = typeof(YamlStackConverter<>).MakeGenericType(args[0]);
                    return (YamlConverter)Activator.CreateInstance(converterType)!;
                }

                if (definition == typeof(ConcurrentQueue<>))
                {
                    var converterType = typeof(YamlConcurrentQueueConverter<>).MakeGenericType(args[0]);
                    return (YamlConverter)Activator.CreateInstance(converterType)!;
                }

                if (definition == typeof(ConcurrentStack<>))
                {
                    var converterType = typeof(YamlConcurrentStackConverter<>).MakeGenericType(args[0]);
                    return (YamlConverter)Activator.CreateInstance(converterType)!;
                }

                if (definition == typeof(ConcurrentBag<>))
                {
                    var converterType = typeof(YamlConcurrentBagConverter<>).MakeGenericType(args[0]);
                    return (YamlConverter)Activator.CreateInstance(converterType)!;
                }

                if (definition == typeof(ArraySegment<>))
                {
                    var converterType = typeof(YamlArraySegmentConverter<>).MakeGenericType(args[0]);
                    return (YamlConverter)Activator.CreateInstance(converterType)!;
                }

                if (definition == typeof(KeyValuePair<,>))
                {
                    var converterType = typeof(YamlKeyValuePairConverter<,>).MakeGenericType(args[0], args[1]);
                    return (YamlConverter)Activator.CreateInstance(converterType)!;
                }

#if NET11_0_OR_GREATER
                if (definition == typeof(System.Numerics.Complex<>) && YamlComplexConverter.CreateGeneric(args[0]) is { } complexConverter)
                {
                    return complexConverter;
                }
#endif
            }

            // The frozen collections are abstract: the instance is always one of their internal implementations.
            if (TryGetGenericBaseType(typeToConvert, typeof(FrozenSet<>), out var frozenSetType))
            {
                var converterType = typeof(YamlFrozenSetConverter<>).MakeGenericType(frozenSetType.GetGenericArguments()[0]);
                return (YamlConverter)Activator.CreateInstance(converterType)!;
            }

            if (TryGetGenericBaseType(typeToConvert, typeof(FrozenDictionary<,>), out var frozenDictionaryType))
            {
                var frozenArguments = frozenDictionaryType.GetGenericArguments();
                var converterType = frozenArguments[0] == typeof(string)
                    ? typeof(YamlFrozenDictionaryConverter<>).MakeGenericType(frozenArguments[1])
                    : typeof(YamlFrozenDictionaryConverter<,>).MakeGenericType(frozenArguments[0], frozenArguments[1]);
                return (YamlConverter)Activator.CreateInstance(converterType)!;
            }

            if (TryGetMutableDictionaryTypes(typeToConvert, out var dictionaryKeyType, out var dictionaryValueType))
            {
                var converterType = dictionaryKeyType == typeof(string)
                    ? typeof(YamlMutableStringDictionaryConverter<,>).MakeGenericType(typeToConvert, dictionaryValueType)
                    : typeof(YamlMutableDictionaryConverter<,,>).MakeGenericType(typeToConvert, dictionaryKeyType, dictionaryValueType);
                return (YamlConverter)Activator.CreateInstance(converterType)!;
            }

            if (TryGetMutableCollectionElementType(typeToConvert, out var collectionElementType))
            {
                var converterType = typeof(YamlMutableCollectionConverter<,>).MakeGenericType(typeToConvert, collectionElementType);
                return (YamlConverter)Activator.CreateInstance(converterType)!;
            }

            var unsupportedReason = GetUnsupportedTypeReason(typeToConvert);
            if (unsupportedReason is null && typeof(IEnumerable).IsAssignableFrom(typeToConvert))
            {
                if (YamlReadOnlyCollectionShape.TryGetDictionary(typeToConvert, out var readOnlyKeyType, out var readOnlyValueType, out var constructor))
                {
                    var converterType = readOnlyKeyType == typeof(string)
                        ? typeof(YamlReadOnlyDictionaryConverter<,>).MakeGenericType(typeToConvert, readOnlyValueType)
                        : typeof(YamlReadOnlyDictionaryConverter<,,>).MakeGenericType(typeToConvert, readOnlyKeyType, readOnlyValueType);
                    return (YamlConverter)Activator.CreateInstance(converterType, [constructor])!;
                }

                if (YamlReadOnlyCollectionShape.TryGetSequence(typeToConvert, out var readOnlyElementType, out constructor))
                {
                    var converterType = typeof(YamlReadOnlyCollectionConverter<,>).MakeGenericType(typeToConvert, readOnlyElementType);
                    return (YamlConverter)Activator.CreateInstance(converterType, [constructor])!;
                }

                if (!YamlReadOnlyCollectionShape.IsSerializedAsObject(typeToConvert, contentConstructor: null))
                {
                    unsupportedReason = YamlReadOnlyCollectionShape.UnsupportedReason;
                }
            }

            if (unsupportedReason is { } reason)
            {
                throw new NotSupportedException($"Type '{typeToConvert}' is not supported: {reason}");
            }

            contractKind = ContractKind.Object;
            return null;
        }

        private static bool TryGetGenericBaseType(Type type, Type genericDefinition, [NotNullWhen(true)] out Type? baseType)
        {
            for (var current = type; current is not null; current = current.BaseType)
            {
                if (current.IsGenericType && current.GetGenericTypeDefinition() == genericDefinition)
                {
                    baseType = current;
                    return true;
                }
            }

            baseType = null;
            return false;
        }

        /// <summary>
        /// Gets why a type that has no built-in converter cannot be serialized as an object made of its public members.
        /// </summary>
        /// <remarks>
        /// A collection of the base class library that none of the collection converters handles, such as
        /// <c>ArrayList</c> or <c>Hashtable</c>, would be written as its public properties (<c>Count</c>, ...)
        /// and read back empty, and the members of a <see cref="Type"/> or a delegate reference each other endlessly.
        /// They are rejected instead. The source generator reports the same types.
        /// </remarks>
        [UnconditionalSuppressMessage(
            "Trimming",
            "IL2070",
            Justification = "This code path is only used by reflection-based serialization. NativeAOT/trimming scenarios should use source-generated metadata.")]
        internal static string? GetUnsupportedTypeReason(Type type)
        {
            if (typeof(Delegate).IsAssignableFrom(type))
            {
                return "delegates cannot be serialized.";
            }

            if (typeof(MemberInfo).IsAssignableFrom(type))
            {
                return "reflection types cannot be serialized.";
            }

            if (type == typeof(IAsyncEnumerable<>) || (type.IsGenericType && type.GetGenericTypeDefinition() == typeof(IAsyncEnumerable<>)) ||
                type.GetInterfaces().Any(static interfaceType => interfaceType.IsGenericType && interfaceType.GetGenericTypeDefinition() == typeof(IAsyncEnumerable<>)))
            {
                return "asynchronous sequences cannot be serialized synchronously. Materialize the sequence into a List<T> first.";
            }

            // Their properties have no setter, so their content would be lost
            if (type == typeof(Range) || type == typeof(Index))
            {
                return "its members are read-only, so it could not be read back. Use a custom converter.";
            }

            if (typeof(IEnumerable).IsAssignableFrom(type) && IsDeclaredInSystemNamespace(type))
            {
                return "this collection type is not supported. Use a supported collection such as List<T>, Dictionary<TKey, TValue>, or an array.";
            }

            return null;
        }

        private static bool IsDeclaredInSystemNamespace(Type type)
        {
            // Every type derives from System.Object, so only the types a collection can derive from are considered.
            for (var current = type; current is not null && current != typeof(object) && current != typeof(ValueType); current = current.BaseType)
            {
                if (current.Namespace is { } ns && (ns == "System" || ns.StartsWith("System.", StringComparison.Ordinal)))
                {
                    return true;
                }
            }

            return false;
        }

        private static bool TryGetMutableDictionaryTypes(
            [DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.Interfaces | DynamicallyAccessedMemberTypes.PublicParameterlessConstructor)] Type type,
            [NotNullWhen(true)] out Type? keyType,
            [NotNullWhen(true)] out Type? valueType)
        {
            keyType = null;
            valueType = null;

            if (type.IsInterface || type.IsAbstract || type.IsValueType || typeof(Nodes.YamlNode).IsAssignableFrom(type) || type.GetConstructor(Type.EmptyTypes) is null)
            {
                return false;
            }

            Type? dictionaryInterface = null;
            foreach (var interfaceType in type.GetInterfaces())
            {
                if (!interfaceType.IsGenericType || interfaceType.GetGenericTypeDefinition() != typeof(IDictionary<,>))
                {
                    continue;
                }

                if (dictionaryInterface is not null && dictionaryInterface != interfaceType)
                {
                    return false;
                }

                dictionaryInterface = interfaceType;
            }

            if (dictionaryInterface is null)
            {
                return false;
            }

            var arguments = dictionaryInterface.GetGenericArguments();
            keyType = arguments[0];
            valueType = arguments[1];
            return true;
        }

        internal static bool TryGetMutableCollectionElementType(
            [DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.Interfaces | DynamicallyAccessedMemberTypes.PublicParameterlessConstructor)] Type type,
            [NotNullWhen(true)] out Type? elementType)
        {
            elementType = null;

            if (type.IsInterface || type.IsAbstract || typeof(IDictionary).IsAssignableFrom(type) || type.GetConstructor(Type.EmptyTypes) is null)
            {
                return false;
            }

            Type? matchedElementType = null;
            foreach (var interfaceType in type.GetInterfaces())
            {
                if (interfaceType.IsGenericType &&
                    (interfaceType.GetGenericTypeDefinition() == typeof(IDictionary<,>) ||
                     interfaceType.GetGenericTypeDefinition() == typeof(IReadOnlyDictionary<,>)))
                {
                    return false;
                }

                if (!interfaceType.IsGenericType || interfaceType.GetGenericTypeDefinition() != typeof(ICollection<>))
                {
                    continue;
                }

                var currentElementType = interfaceType.GetGenericArguments()[0];
                if (matchedElementType is not null && matchedElementType != currentElementType)
                {
                    return false;
                }

                matchedElementType = currentElementType;
            }

            elementType = matchedElementType;
            return elementType is not null;
        }
    }
}
