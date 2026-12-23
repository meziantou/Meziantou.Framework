using System.Collections.Concurrent;
using System.Diagnostics;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using System.Xml.Linq;

namespace Meziantou.Framework.Assertions;

public partial class Assert
{
    private const string StructuralValuesDifferReason = "Values differ.";
    private const string OpaqueStreamReason = "Assert.Equivalent does not read streams. Read the two streams and compare their content explicitly.";
    private const string OpaqueHttpContentReason = "Assert.Equivalent does not read HTTP contents. Read the two contents and compare them explicitly.";
    private const string StructuralMemberThrewReason = "Member getter threw an exception.";

    private static readonly ConcurrentDictionary<Type, StructuralTypeInfo> StructuralTypeInfos = new();
    private static readonly ConcurrentDictionary<StructuralMemberPairsCacheKey, StructuralMemberPairing> StructuralMemberPairingsCache = new();

    /// <summary>Public key tokens of the assemblies that ship with .NET.</summary>
    private static readonly string[] FrameworkPublicKeyTokens = ["7cec85d7bea7798e", "b03f5f7f11d50a3a", "cc7b13ffcd2ddd51", "b77a5c561934e089", "31bf3856ad364e35"];

    public static void Equivalent(object? expected, object? actual, string? message = null, [CallerArgumentExpression(nameof(actual))] string? actualExpression = null, [CallerArgumentExpression(nameof(expected))] string? expectedExpression = null)
    {
        Equivalent(expected, actual, options: null, message, actualExpression, expectedExpression);
    }

    public static void Equivalent(object? expected, object? actual, EquivalentOptions? options, string? message = null, [CallerArgumentExpression(nameof(actual))] string? actualExpression = null, [CallerArgumentExpression(nameof(expected))] string? expectedExpression = null)
    {
        var comparisonOptions = StructuralComparisonOptions.Create(options);

        // Comparing two values that are not walked structurally needs none of the state the walk carries, so the
        // common case of a scalar or a string allocates nothing.
        if (TryCompareStructuralLeaves(expected, actual, comparisonOptions, out var areEquivalent))
        {
            if (areEquivalent)
                return;

            throw new AssertionException(ErrorFormatter.Format(new EquivalentAssertionError(expected, actual, StructuralPath.Root, StructuralValuesDifferReason, message, actualExpression, expectedExpression)));
        }

        var comparer = new StructuralComparer(comparisonOptions, reportDifference: true);
        if (comparer.AreEquivalent(expected, actual))
            return;

        var difference = comparer.Difference;
        Debug.Assert(difference is not null);
        throw new AssertionException(ErrorFormatter.Format(new EquivalentAssertionError(difference.ExpectedValue, difference.ActualValue, difference.Path, difference.Reason, message, actualExpression, expectedExpression)));
    }

    /// <summary>Reports whether the values are equivalent without describing how they differ.</summary>
    private static bool AreStructurallyEquivalent(object? expected, object? actual, StructuralComparisonOptions options)
    {
        if (TryCompareStructuralLeaves(expected, actual, options, out var areEquivalent))
            return areEquivalent;

        return new StructuralComparer(options, reportDifference: false).AreEquivalent(expected, actual);
    }

    /// <summary>Compares the values when neither of them needs to be walked, and reports whether it could.</summary>
    private static bool TryCompareStructuralLeaves(object? expected, object? actual, StructuralComparisonOptions options, out bool areEquivalent)
    {
        if (object.ReferenceEquals(expected, actual))
        {
            areEquivalent = true;
            return true;
        }

        if (expected is null || actual is null)
        {
            areEquivalent = IsJsonNull(expected ?? actual!);
            return true;
        }

        if (GetStructuralTypeInfo(expected.GetType()).Kind is StructuralTypeKind.Leaf || GetStructuralTypeInfo(actual.GetType()).Kind is StructuralTypeKind.Leaf)
        {
            areEquivalent = StructuralValuesEqual(expected, actual, options);
            return true;
        }

        areEquivalent = false;
        return false;
    }

    private static bool StructuralValuesEqual(object? expected, object? actual, StructuralComparisonOptions options)
    {
        if (expected is string expectedString && actual is string actualString)
            return string.Equals(expectedString, actualString, options.StringComparison);

        return ValuesEqual(expected, actual);
    }

    /// <summary>Reports whether the value is a <see cref="JsonElement"/> that holds a JSON null. A <see cref="JsonNode"/> represents it as <see langword="null"/>.</summary>
    private static bool IsJsonNull(object value)
    {
        return GetStructuralTypeInfo(value.GetType()).Kind is StructuralTypeKind.Json && IsJsonNullElement(value);

        [MethodImpl(MethodImplOptions.NoInlining)]
        static bool IsJsonNullElement(object value) => value is JsonElement { ValueKind: JsonValueKind.Null };
    }

    private static StructuralTypeInfo GetStructuralTypeInfo(Type type)
    {
        return StructuralTypeInfos.GetOrAdd(type, CreateStructuralTypeInfo);
    }

    private static StructuralTypeInfo CreateStructuralTypeInfo(Type type)
    {
        if (type == typeof(StructuralThrownValue))
            return new StructuralTypeInfo(type, StructuralTypeKind.ThrownValue);

        if (IsSimpleStructuralValue(type))
            return new StructuralTypeInfo(type, StructuralTypeKind.Leaf) { IsHashSafeLeaf = IsHashSafeLeafType(type) };

        // The namespace is checked first, so comparing unrelated values does not load System.Text.Json or System.Xml.Linq.
        if (IsDefinedInNamespace(type, "System.Text.Json") && IsJsonType(type))
            return new StructuralTypeInfo(type, StructuralTypeKind.Json);

        if (IsDefinedInNamespace(type, "System.Xml.Linq") && IsXmlType(type))
            return new StructuralTypeInfo(type, StructuralTypeKind.Xml);

        if (IsClassOrDerivedFrom(type, "System.Xml", nameof(System.Xml.XmlNode)))
            return new StructuralTypeInfo(type, StructuralTypeKind.Xml);

        if (typeof(Stream).IsAssignableFrom(type) || IsClassOrDerivedFrom(type, "System.Net.Http", "HttpContent"))
            return new StructuralTypeInfo(type, StructuralTypeKind.Opaque);

        if (type == typeof(StringBuilder))
            return new StructuralTypeInfo(type, StructuralTypeKind.StringBuilder);

        if (typeof(FileSystemInfo).IsAssignableFrom(type))
            return new StructuralTypeInfo(type, StructuralTypeKind.FileSystemInfo);

        if (typeof(Regex).IsAssignableFrom(type))
            return new StructuralTypeInfo(type, StructuralTypeKind.Regex);

        // Memory<T>, ReadOnlyMemory<T> and ReadOnlySequence<T> are sequences that do not implement IEnumerable. Walking
        // their members would compare where the content is stored rather than the content itself.
        if (IsMemoryType(type))
        {
            var toArrayMethod = type.GetMethod(nameof(Memory<int>.ToArray), Type.EmptyTypes)!;
            return new StructuralTypeInfo(type, StructuralTypeKind.Object) { GetSequenceItems = value => (System.Collections.IEnumerable)toArrayMethod.Invoke(value, parameters: null)! };
        }

        if (type.IsConstructedGenericType && type.GetGenericTypeDefinition() == typeof(System.Buffers.ReadOnlySequence<>))
        {
            var toArrayMethod = typeof(System.Buffers.BuffersExtensions).GetMethod(nameof(System.Buffers.BuffersExtensions.ToArray), PublicStatic)!.MakeGenericMethod(type.GetGenericArguments());
            return new StructuralTypeInfo(type, StructuralTypeKind.Object) { GetSequenceItems = value => (System.Collections.IEnumerable)toArrayMethod.Invoke(obj: null, [value])! };
        }

        if (type.IsArray && type.GetArrayRank() > 1)
            return new StructuralTypeInfo(type, StructuralTypeKind.MultiDimensionalArray);

        if (typeof(System.Collections.IEnumerable).IsAssignableFrom(type))
            return new StructuralTypeInfo(type, StructuralTypeKind.Enumerable) { CollectionKind = GetStructuralCollectionKind(type), LeafSequenceKind = GetLeafSequenceKind(type), GroupingKeyAccessor = GetSequenceTypeInfo(type).GroupingKeyAccessor };

        return new StructuralTypeInfo(type, StructuralTypeKind.Object)
        {
            UsesEquality = UsesFrameworkEquality(type),
            IsKeyValuePair = type.IsConstructedGenericType && type.GetGenericTypeDefinition() == typeof(KeyValuePair<,>),
        };
    }

    private static bool IsSimpleStructuralValue(Type type)
    {
        return IsHashSafeLeafType(type)
            || type == typeof(Uri)
            || type == typeof(Version)
            || typeof(MemberInfo).IsAssignableFrom(type)
            || typeof(Assembly).IsAssignableFrom(type)
            || typeof(Module).IsAssignableFrom(type)
            || typeof(CultureInfo).IsAssignableFrom(type)
            || typeof(System.Net.IPAddress).IsAssignableFrom(type)
            || IsNumberType(type);
    }

    /// <summary>
    /// Reports whether values of the type are equivalent exactly when <see cref="object.Equals(object)"/> says so, and
    /// hash consistently with it. Only such values can be paired or told apart through their hash code.
    /// </summary>
    private static bool IsHashSafeLeafType(Type type)
    {
        return type.IsPrimitive
            || type.IsEnum
            || type == typeof(string)
            || type == typeof(decimal)
            || type == typeof(DateTime)
            || type == typeof(DateTimeOffset)
            || type == typeof(DateOnly)
            || type == typeof(TimeOnly)
            || type == typeof(TimeSpan)
            || type == typeof(Guid);
    }

    /// <summary>
    /// Reports whether the type is a number, such as <see cref="Int128"/>, <see cref="Half"/> or <see cref="System.Numerics.BigInteger"/>.
    /// The public properties of a number describe it (IsZero, Sign, …) without identifying it, so a number is a leaf.
    /// </summary>
    private static bool IsNumberType(Type type)
    {
        foreach (var @interface in type.GetInterfaces())
        {
            if (@interface.IsGenericType && @interface.GetGenericTypeDefinition() == typeof(System.Numerics.INumberBase<>))
                return true;
        }

        return false;
    }

    private static bool IsDefinedInNamespace(Type type, string @namespace)
    {
        for (var current = type; current is not null; current = current.BaseType)
        {
            if (current.Namespace is { } currentNamespace && currentNamespace.StartsWith(@namespace, StringComparison.Ordinal))
                return true;
        }

        return false;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static bool IsJsonType(Type type)
    {
        return type == typeof(JsonElement) || typeof(JsonNode).IsAssignableFrom(type);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static bool IsXmlType(Type type)
    {
        return typeof(XNode).IsAssignableFrom(type) || typeof(XAttribute).IsAssignableFrom(type);
    }

    /// <summary>
    /// Reports whether two values of the type are compared with their own equality rather than member by member. A type
    /// that ships with .NET and defines its equality describes a value (IPAddress, CultureInfo, Encoding, …), and its
    /// public members often do not identify that value. Tuples are still walked so that their items are compared structurally.
    /// </summary>
    private static bool UsesFrameworkEquality(Type type)
    {
        if (typeof(ITuple).IsAssignableFrom(type) || !IsFrameworkAssembly(type.Assembly))
            return false;

        foreach (var @interface in type.GetInterfaces())
        {
            if (@interface.IsConstructedGenericType && @interface.GetGenericTypeDefinition() == typeof(IEquatable<>) && @interface.GenericTypeArguments[0] == type)
                return true;
        }

        var equalsMethod = type.GetMethod(nameof(object.Equals), BindingFlags.Public | BindingFlags.Instance, [typeof(object)]);
        return equalsMethod?.DeclaringType is { } declaringType && declaringType != typeof(object) && declaringType != typeof(ValueType);
    }

    private static bool IsFrameworkAssembly(Assembly assembly)
    {
        var name = assembly.GetName();
        if (name.Name is not ("System" or "mscorlib" or "netstandard") && name.Name?.StartsWith("System.", StringComparison.Ordinal) is not true)
            return false;

        // A third-party package can use a System.* name, so the assembly must also be signed by Microsoft.
        var publicKeyToken = name.GetPublicKeyToken();
        return publicKeyToken is { Length: > 0 } && FrameworkPublicKeyTokens.Contains(Convert.ToHexStringLower(publicKeyToken), StringComparer.Ordinal);
    }

    private static StructuralCollectionKind GetStructuralCollectionKind(Type type)
    {
        // Its enumerator only returns the names.
        if (GetSequenceTypeInfo(type).Kind is SequenceContentKind.NameValueCollection)
            return StructuralCollectionKind.Dictionary;

        var result = StructuralCollectionKind.Sequence;
        foreach (var @interface in type.GetInterfaces())
        {
            if (@interface == typeof(System.Collections.IDictionary))
                return StructuralCollectionKind.Dictionary;

            if (!@interface.IsGenericType)
                continue;

            var definition = @interface.GetGenericTypeDefinition();
            if (definition == typeof(IDictionary<,>) || definition == typeof(IReadOnlyDictionary<,>))
                return StructuralCollectionKind.Dictionary;

            if (definition == typeof(ISet<>) || definition == typeof(IReadOnlySet<>))
            {
                result = StructuralCollectionKind.Set;
            }
        }

        return result;
    }

    private static StructuralMemberPairing GetStructuralMemberPairing(StructuralTypeInfo expectedInfo, StructuralTypeInfo actualInfo, bool ignoreMemberNameCase)
    {
        if (expectedInfo == actualInfo)
            return expectedInfo.MemberSet.IdentityPairing;

        return StructuralMemberPairingsCache.GetOrAdd(new StructuralMemberPairsCacheKey(expectedInfo.Type, actualInfo.Type, ignoreMemberNameCase), CreateStructuralMemberPairing);
    }

    /// <summary>
    /// Pairs the members of two types by name. Members with the same name are paired first, so when the case of names is
    /// ignored, members whose names differ only by case are still all compared rather than one of them being dropped.
    /// </summary>
    private static StructuralMemberPairing CreateStructuralMemberPairing(StructuralMemberPairsCacheKey key)
    {
        var expectedMembers = GetStructuralTypeInfo(key.ExpectedType).MemberSet;
        var actualMembers = GetStructuralTypeInfo(key.ActualType).MemberSet;
        var actualIndexes = new int[expectedMembers.Members.Length];
        var matchedActualIndexes = new bool[actualMembers.Members.Length];
        for (var expectedIndex = 0; expectedIndex < expectedMembers.Members.Length; expectedIndex++)
        {
            actualIndexes[expectedIndex] = -1;
            if (actualMembers.IndexByName.TryGetValue(expectedMembers.Members[expectedIndex].Name, out var actualIndex))
            {
                actualIndexes[expectedIndex] = actualIndex;
                matchedActualIndexes[actualIndex] = true;
            }
        }

        if (key.IgnoreMemberNameCase)
        {
            for (var expectedIndex = 0; expectedIndex < expectedMembers.Members.Length; expectedIndex++)
            {
                if (actualIndexes[expectedIndex] >= 0)
                    continue;

                for (var actualIndex = 0; actualIndex < actualMembers.Members.Length; actualIndex++)
                {
                    if (!matchedActualIndexes[actualIndex] && string.Equals(expectedMembers.Members[expectedIndex].Name, actualMembers.Members[actualIndex].Name, StringComparison.OrdinalIgnoreCase))
                    {
                        actualIndexes[expectedIndex] = actualIndex;
                        matchedActualIndexes[actualIndex] = true;
                        break;
                    }
                }
            }
        }

        var result = new List<StructuralMemberPair>(expectedMembers.Members.Length + actualMembers.Members.Length);
        for (var expectedIndex = 0; expectedIndex < expectedMembers.Members.Length; expectedIndex++)
        {
            var actualIndex = actualIndexes[expectedIndex];
            result.Add(new StructuralMemberPair(expectedMembers.Members[expectedIndex], actualIndex >= 0 ? actualMembers.Members[actualIndex] : null));
        }

        for (var actualIndex = 0; actualIndex < actualMembers.Members.Length; actualIndex++)
        {
            if (!matchedActualIndexes[actualIndex])
            {
                result.Add(new StructuralMemberPair(expected: null, actualMembers.Members[actualIndex]));
            }
        }

        return new StructuralMemberPairing([.. result]);
    }

    /// <summary>Reports whether reflection can read a member of the type as an object that can be compared.</summary>
    private static bool CanReadStructuralMember(Type type)
    {
        if (type.IsByRef)
        {
            type = type.GetElementType()!;
        }

        // A ref struct such as Span<T> cannot be boxed, so reading it throws, and a pointer is an address rather than a value.
        return !type.IsByRefLike && !type.IsPointer && !type.IsFunctionPointer;
    }

    private static bool TryGetStructuralDictionaryEntries(System.Collections.IEnumerable dictionary, [NotNullWhen(true)] out List<KeyValuePair<object?, object?>>? entries)
    {
        if (GetSequenceContentKind(dictionary) is SequenceContentKind.NameValueCollection)
        {
            entries = GetNameValueCollectionEntries(dictionary);
            return true;
        }

        entries = [];
        if (dictionary is System.Collections.IDictionary nonGenericDictionary)
        {
            var enumerator = nonGenericDictionary.GetEnumerator();
            try
            {
                while (enumerator.MoveNext())
                {
                    entries.Add(new KeyValuePair<object?, object?>(enumerator.Key, enumerator.Value));
                }
            }
            finally
            {
                (enumerator as IDisposable)?.Dispose();
            }

            return true;
        }

        // The entries are read before deciding, as a type can implement a dictionary interface and still enumerate
        // something else than key/value pairs.
        foreach (var item in dictionary)
        {
            if (item is null || GetStructuralTypeInfo(item.GetType()) is not { IsKeyValuePair: true } itemInfo)
            {
                entries = null;
                return false;
            }

            var memberSet = itemInfo.MemberSet;
            var key = memberSet.Members[memberSet.IndexByName[nameof(KeyValuePair<object, object>.Key)]].GetValue(item);
            var value = memberSet.Members[memberSet.IndexByName[nameof(KeyValuePair<object, object>.Value)]].GetValue(item);
            entries.Add(new KeyValuePair<object?, object?>(key, value));
        }

        return true;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static object NormalizeJsonValue(object value)
    {
        // A parsed JsonValue wraps a JsonElement; unwrapping it lets a JsonNode be compared with a JsonElement.
        return value is JsonValue jsonValue && jsonValue.TryGetValue<JsonElement>(out var element) ? element : value;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static StructuralJsonShape GetJsonShape(object value)
    {
        return value switch
        {
            JsonElement element => element.ValueKind switch
            {
                JsonValueKind.Object => StructuralJsonShape.Object,
                JsonValueKind.Array => StructuralJsonShape.Array,
                JsonValueKind.String => StructuralJsonShape.String,
                _ => StructuralJsonShape.Scalar,
            },
            JsonObject => StructuralJsonShape.Object,
            JsonArray => StructuralJsonShape.Array,
            JsonValue jsonValue when jsonValue.GetValueKind() is JsonValueKind.String && jsonValue.TryGetValue<string>(out _) => StructuralJsonShape.String,
            JsonValue => StructuralJsonShape.Scalar,
            _ => StructuralJsonShape.None,
        };
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static List<KeyValuePair<object?, object?>>? TryGetJsonObjectEntries(object value)
    {
        var entries = new List<KeyValuePair<object?, object?>>();
        if (value is JsonElement element)
        {
            foreach (var property in element.EnumerateObject())
            {
                // A JSON null is null, the way JsonNode represents it.
                if (TryGetJsonPropertyName(property) is not { } name)
                    return null;

                entries.Add(new KeyValuePair<object?, object?>(name, property.Value.ValueKind is JsonValueKind.Null ? null : property.Value));
            }
        }
        else
        {
            try
            {
                foreach (var property in (JsonObject)value)
                {
                    entries.Add(new KeyValuePair<object?, object?>(property.Key, property.Value));
                }
            }
            catch (InvalidOperationException)
            {
                // The object has a name with a lone surrogate, and gives no access to the text of its document.
                return null;
            }
        }

        return entries;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static List<object?> GetJsonArrayItems(object value)
    {
        var items = new List<object?>();
        if (value is JsonElement element)
        {
            foreach (var item in element.EnumerateArray())
            {
                items.Add(item.ValueKind is JsonValueKind.Null ? null : item);
            }
        }
        else
        {
            foreach (var item in (JsonArray)value)
            {
                items.Add(item);
            }
        }

        return items;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static string? TryGetJsonString(object value)
    {
        try
        {
            return value is JsonElement element ? element.GetString() : ((JsonValue)value).GetValue<string>();
        }
        catch (InvalidOperationException)
        {
            return value is JsonElement element ? TryDecodeJsonText(JsonMarshal.GetRawUtf8Value(element)[1..^1]) : null;
        }
    }

    private static string? TryGetJsonPropertyName(JsonProperty property)
    {
        try
        {
            return property.Name;
        }
        catch (InvalidOperationException)
        {
            return TryDecodeJsonText(JsonMarshal.GetRawUtf8PropertyName(property));
        }
    }

    /// <summary>
    /// Decodes the content of a JSON string that escapes a lone surrogate, such as <c>"\ud800"</c>. The document is valid,
    /// but <c>System.Text.Json</c> refuses to read the string, as it is not a valid text.
    /// </summary>
    /// <returns>The string, or <see langword="null"/> when the document is not encoded in UTF-8.</returns>
    private static string? TryDecodeJsonText(ReadOnlySpan<byte> utf8)
    {
        if (!System.Text.Unicode.Utf8.IsValid(utf8))
            return null;

        var text = Encoding.UTF8.GetString(utf8);
        var builder = new StringBuilder(text.Length);
        for (var i = 0; i < text.Length; i++)
        {
            if (text[i] is not '\\')
            {
                builder.Append(text[i]);
                continue;
            }

            i++;
            switch (text[i])
            {
                case 'b':
                    builder.Append('\b');
                    break;
                case 'f':
                    builder.Append('\f');
                    break;
                case 'n':
                    builder.Append('\n');
                    break;
                case 'r':
                    builder.Append('\r');
                    break;
                case 't':
                    builder.Append('\t');
                    break;
                case 'u':
                    builder.Append((char)ushort.Parse(text.AsSpan(i + 1, 4), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture));
                    i += 4;
                    break;
                default:
                    builder.Append(text[i]);
                    break;
            }
        }

        return builder.ToString();
    }

    /// <summary>Compares two JSON strings that may not be valid texts, as they are written in their document.</summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static bool RawJsonStringsEqual(object expected, object actual)
    {
        return expected is JsonElement expectedElement && actual is JsonElement actualElement
            && JsonMarshal.GetRawUtf8Value(expectedElement).SequenceEqual(JsonMarshal.GetRawUtf8Value(actualElement));
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static bool JsonScalarsEqual(object expected, object actual)
    {
        if (expected is JsonElement expectedElement && actual is JsonElement actualElement)
        {
            if (expectedElement.ValueKind is JsonValueKind.Undefined || actualElement.ValueKind is JsonValueKind.Undefined)
                return expectedElement.ValueKind == actualElement.ValueKind;

            return JsonElement.DeepEquals(expectedElement, actualElement);
        }

        if (expected is JsonElement { ValueKind: JsonValueKind.Undefined } || actual is JsonElement { ValueKind: JsonValueKind.Undefined })
            return false;

        return JsonNode.DeepEquals(ToJsonNode(expected), ToJsonNode(actual));

        static JsonNode? ToJsonNode(object value) => value is JsonElement element ? JsonValue.Create(element) : (JsonNode)value;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static bool XmlValuesEqual(object expected, object actual)
    {
        return (expected, actual) switch
        {
            (XNode expectedNode, XNode actualNode) => XNode.DeepEquals(expectedNode, actualNode),
            (System.Xml.XmlNode, System.Xml.XmlNode) => XmlNodesEqual(expected, actual),
            (XAttribute expectedAttribute, XAttribute actualAttribute) => expectedAttribute.Name == actualAttribute.Name && string.Equals(expectedAttribute.Value, actualAttribute.Value, StringComparison.Ordinal),
            _ => false,
        };
    }

    private static string FormatArrayDimensions(Array array)
    {
        var builder = new StringBuilder();
        for (var dimension = 0; dimension < array.Rank; dimension++)
        {
            if (dimension > 0)
            {
                builder.Append('x');
            }

            builder.Append(array.GetLength(dimension).ToString(CultureInfo.InvariantCulture));
        }

        return builder.ToString();
    }

    /// <summary>
    /// Walks two values to decide whether they are equivalent. Describing a difference is only needed for the one that is
    /// reported, so the path is formatted only while reporting is enabled, and never while trying candidate pairings.
    /// </summary>
    private sealed class StructuralComparer(StructuralComparisonOptions options, bool reportDifference)
    {
        /// <summary>Number of visited pairs searched linearly before they are indexed in <see cref="_visited"/>.</summary>
        private const int MaxLinearlySearchedVisitedPairs = 8;

        /// <summary>Number of items of a collection that contribute to a signature when their order matters.</summary>
        private const int MaxOrderedSignatureItems = 8;

        /// <summary>Number of items up to which the items of a collection contribute to a signature when their order does not matter.</summary>
        private const int MaxUnorderedSignatureItems = 64;

        // _visitedAdditions holds the visited pairs in the order they were visited, which is what a candidate comparison
        // rolls back. Most comparisons visit a few objects, so the pairs are only indexed once there are enough of them.
        private readonly List<StructuralReferencePair> _visitedAdditions = [];
        private HashSet<StructuralReferencePair>? _visited;
        private readonly StructuralPath _path = new();
        private int _suppressedReportingCount = reportDifference ? 0 : 1;
        private int _threadCount;

        public StructuralDifference? Difference { get; private set; }

        private bool IsReporting => _suppressedReportingCount is 0;

        public bool AreEquivalent(object? expected, object? actual)
        {
            if (object.ReferenceEquals(expected, actual))
                return true;

            if (expected is null || actual is null)
                return IsJsonNull(expected ?? actual!) || Fail(expected, actual, (expected ?? actual) is StructuralThrownValue ? StructuralMemberThrewReason : StructuralValuesDifferReason);

            // Strings are the most common leaves. Comparing them as the leaf comparison below does skips looking up the
            // information of their type.
            if (expected is string expectedString && actual is string actualString)
                return string.Equals(expectedString, actualString, options.StringComparison) || Fail(expected, actual, StructuralValuesDifferReason);

            var expectedInfo = GetStructuralTypeInfo(expected.GetType());
            var actualInfo = GetStructuralTypeInfo(actual.GetType());
            if (expectedInfo.Kind is StructuralTypeKind.ThrownValue || actualInfo.Kind is StructuralTypeKind.ThrownValue)
                return CompareThrownValues(expected, actual);

            if (expectedInfo.Kind is StructuralTypeKind.Leaf || actualInfo.Kind is StructuralTypeKind.Leaf)
                return StructuralValuesEqual(expected, actual, options) || Fail(expected, actual, StructuralValuesDifferReason);

            if (expectedInfo.Kind is StructuralTypeKind.Json || actualInfo.Kind is StructuralTypeKind.Json)
            {
                if (!RuntimeHelpers.TryEnsureSufficientExecutionStack())
                    return CompareOnNewThread(() => CompareJson(expected, actual), ref _threadCount);

                return CompareJson(expected, actual);
            }

            if (IsSpecialLeaf(expectedInfo.Kind) || IsSpecialLeaf(actualInfo.Kind))
                return CompareSpecialLeaves(expected, expectedInfo, actual, actualInfo);

            if (expectedInfo.UsesEquality && expectedInfo == actualInfo)
                return ValuesEqual(expected, actual) || Fail(expected, actual, StructuralValuesDifferReason);

            if (!RuntimeHelpers.TryEnsureSufficientExecutionStack())
                return CompareOnNewThread(() => AreEquivalent(expected, actual), ref _threadCount);

            if (!expectedInfo.Type.IsValueType && !actualInfo.Type.IsValueType)
            {
                if (!TryVisit(new StructuralReferencePair(expected, actual)))
                    return true;
            }

            if (expectedInfo.GetSequenceItems is not null)
            {
                expected = expectedInfo.GetSequenceItems(expected);
                expectedInfo = GetStructuralTypeInfo(expected.GetType());
            }

            if (actualInfo.GetSequenceItems is not null)
            {
                actual = actualInfo.GetSequenceItems(actual);
                actualInfo = GetStructuralTypeInfo(actual.GetType());
            }

            if (expectedInfo.Kind is StructuralTypeKind.MultiDimensionalArray || actualInfo.Kind is StructuralTypeKind.MultiDimensionalArray)
                return CompareMultiDimensionalArrays(expected, actual);

            if (expected is System.Collections.IEnumerable expectedEnumerable && actual is System.Collections.IEnumerable actualEnumerable)
                return CompareEnumerables(expectedEnumerable, expectedInfo, actualEnumerable, actualInfo);

            return CompareMembers(expected, expectedInfo, actual, actualInfo);
        }

        private static bool IsSpecialLeaf(StructuralTypeKind kind)
        {
            return kind is StructuralTypeKind.StringBuilder or StructuralTypeKind.FileSystemInfo or StructuralTypeKind.Regex or StructuralTypeKind.Xml or StructuralTypeKind.Opaque;
        }

        private bool Fail(object? expected, object? actual, string reason)
        {
            if (IsReporting)
            {
                Difference = new StructuralDifference(_path.ToString(), expected, actual, reason);
            }

            return false;
        }

        private void PushMember(string name)
        {
            if (IsReporting)
            {
                _path.Push(StructuralPathSegment.ForMember(name));
            }
        }

        private void PushIndex(int index, int[]? lengths)
        {
            if (IsReporting)
            {
                _path.Push(StructuralPathSegment.ForIndex(index, lengths));
            }
        }

        private void PushKey(object? key)
        {
            if (IsReporting)
            {
                _path.Push(StructuralPathSegment.ForKey(key));
            }
        }

        private void Pop()
        {
            if (IsReporting)
            {
                _path.Pop();
            }
        }

        /// <summary>Compares a candidate pairing without reporting, and forgets what it visited so later candidates are compared in full.</summary>
        private bool IsEquivalentCandidate(object? expected, object? actual)
        {
            var visitedAdditionsCount = _visitedAdditions.Count;
            _suppressedReportingCount++;
            var result = AreEquivalent(expected, actual);
            _suppressedReportingCount--;

            for (var index = _visitedAdditions.Count - 1; index >= visitedAdditionsCount; index--)
            {
                _visited?.Remove(_visitedAdditions[index]);
                _visitedAdditions.RemoveAt(index);
            }

            return result;
        }

        /// <summary>Records that the pair is being compared, and returns <see langword="false"/> when it already was.</summary>
        private bool TryVisit(StructuralReferencePair pair)
        {
            if (_visited is null)
            {
                foreach (var visitedPair in CollectionsMarshal.AsSpan(_visitedAdditions))
                {
                    if (visitedPair.Equals(pair))
                        return false;
                }

                if (_visitedAdditions.Count < MaxLinearlySearchedVisitedPairs)
                {
                    _visitedAdditions.Add(pair);
                    return true;
                }

                _visited = [.. _visitedAdditions];
            }

            if (!_visited.Add(pair))
                return false;

            _visitedAdditions.Add(pair);
            return true;
        }

        private bool CompareThrownValues(object expected, object actual)
        {
            if (expected is StructuralThrownValue expectedThrown && actual is StructuralThrownValue actualThrown && expectedThrown.ExceptionType == actualThrown.ExceptionType)
                return true;

            return Fail(expected, actual, StructuralMemberThrewReason);
        }

        private bool CompareSpecialLeaves(object expected, StructuralTypeInfo expectedInfo, object actual, StructuralTypeInfo actualInfo)
        {
            if (expectedInfo.Kind != actualInfo.Kind)
                return ValuesEqual(expected, actual) || Fail(expected, actual, StructuralValuesDifferReason);

            switch (expectedInfo.Kind)
            {
                case StructuralTypeKind.StringBuilder:
                    var expectedText = expected.ToString();
                    var actualText = actual.ToString();
                    return string.Equals(expectedText, actualText, options.StringComparison) || Fail(expectedText, actualText, StructuralValuesDifferReason);

                case StructuralTypeKind.FileSystemInfo:
                    return (expectedInfo == actualInfo && string.Equals(((FileSystemInfo)expected).FullName, ((FileSystemInfo)actual).FullName, StringComparison.Ordinal))
                        || Fail(expected, actual, StructuralValuesDifferReason);

                case StructuralTypeKind.Regex:
                    var expectedRegex = (Regex)expected;
                    var actualRegex = (Regex)actual;
                    return (expectedInfo == actualInfo
                            && string.Equals(expectedRegex.ToString(), actualRegex.ToString(), StringComparison.Ordinal)
                            && expectedRegex.Options == actualRegex.Options
                            && expectedRegex.MatchTimeout == actualRegex.MatchTimeout)
                        || Fail(expected, actual, StructuralValuesDifferReason);

                case StructuralTypeKind.Opaque:
                    if (expected is MemoryStream expectedStream && actual is MemoryStream actualStream)
                        return expectedStream.ToArray().AsSpan().SequenceEqual(actualStream.ToArray()) || Fail(expected, actual, "The bytes of the streams differ.");

                    // Their public members say nothing of the data they hold, and reading it would consume it.
                    return Fail(expected, actual, expected is Stream ? OpaqueStreamReason : OpaqueHttpContentReason);

                default:
                    return XmlValuesEqual(expected, actual) || Fail(expected, actual, StructuralValuesDifferReason);
            }
        }

        /// <summary>
        /// Compares JSON values the way the data they hold is compared elsewhere: objects as dictionaries of their
        /// properties, arrays as collections and strings as strings, so the options apply to them. Other values are
        /// compared with <see cref="JsonElement.DeepEquals"/> and <see cref="JsonNode.DeepEquals"/>.
        /// </summary>
        [MethodImpl(MethodImplOptions.NoInlining)]
        private bool CompareJson(object expected, object actual)
        {
            expected = NormalizeJsonValue(expected);
            actual = NormalizeJsonValue(actual);
            var expectedShape = GetJsonShape(expected);
            var actualShape = GetJsonShape(actual);
            if (expectedShape is StructuralJsonShape.None || actualShape is StructuralJsonShape.None)
                return ValuesEqual(expected, actual) || Fail(expected, actual, StructuralValuesDifferReason);

            if (expectedShape is StructuralJsonShape.Object && actualShape is StructuralJsonShape.Object)
            {
                if (TryGetJsonObjectEntries(expected) is not { } expectedEntries || TryGetJsonObjectEntries(actual) is not { } actualEntries)
                    return Fail(expected, actual, "The names of the properties of a JSON object cannot be read, as one of them is not a valid text.");

                return CompareDictionaryEntries(expectedEntries, actualEntries);
            }

            if (expectedShape is StructuralJsonShape.Array && actualShape is StructuralJsonShape.Array)
            {
                var expectedItems = GetJsonArrayItems(expected);
                var actualItems = GetJsonArrayItems(actual);
                return options.IgnoreCollectionOrder ? CompareUnordered(expectedItems, actualItems, expectedLengths: null, actualLengths: null) : CompareOrdered(expectedItems, actualItems, lengths: null);
            }

            if (expectedShape is StructuralJsonShape.String && actualShape is StructuralJsonShape.String)
            {
                var expectedString = TryGetJsonString(expected);
                var actualString = TryGetJsonString(actual);
                if (expectedString is null || actualString is null)
                    return RawJsonStringsEqual(expected, actual) || Fail(expected, actual, StructuralValuesDifferReason);

                return string.Equals(expectedString, actualString, options.StringComparison) || Fail(expectedString, actualString, StructuralValuesDifferReason);
            }

            var isContainer = expectedShape is StructuralJsonShape.Object or StructuralJsonShape.Array || actualShape is StructuralJsonShape.Object or StructuralJsonShape.Array;
            return (!isContainer && JsonScalarsEqual(expected, actual)) || Fail(expected, actual, StructuralValuesDifferReason);
        }

        private bool CompareMultiDimensionalArrays(object expected, object actual)
        {
            if (expected is not Array expectedArray || actual is not Array actualArray || expectedArray.Rank != actualArray.Rank)
                return Fail(expected, actual, "Array ranks differ.");

            var lengths = new int[expectedArray.Rank];
            for (var dimension = 0; dimension < lengths.Length; dimension++)
            {
                lengths[dimension] = expectedArray.GetLength(dimension);
                if (lengths[dimension] != actualArray.GetLength(dimension))
                    return Fail(expected, actual, IsReporting ? "Array dimensions differ: expected " + FormatArrayDimensions(expectedArray) + ", actual " + FormatArrayDimensions(actualArray) + "." : string.Empty);
            }

            if (options.IgnoreCollectionOrder)
                return CompareUnordered([.. EnumerateObjects(expectedArray)], [.. EnumerateObjects(actualArray)], lengths, lengths);

            return CompareOrdered(expectedArray, actualArray, lengths);
        }

        private bool CompareEnumerables(System.Collections.IEnumerable expected, StructuralTypeInfo expectedInfo, System.Collections.IEnumerable actual, StructuralTypeInfo actualInfo)
        {
            // A default ImmutableArray<T> throws on enumeration. It only equals another one, like a null collection.
            var expectedIsDefault = IsDefaultImmutableArray(expected);
            var actualIsDefault = IsDefaultImmutableArray(actual);
            if (expectedIsDefault || actualIsDefault)
                return (expectedIsDefault && actualIsDefault) || Fail(expected, actual, StructuralValuesDifferReason);

            if (expectedInfo.GroupingKeyAccessor is not null && actualInfo.GroupingKeyAccessor is not null)
            {
                PushMember(nameof(IGrouping<,>.Key));
                if (!AreEquivalent(expectedInfo.GroupingKeyAccessor.GetKey(expected), actualInfo.GroupingKeyAccessor.GetKey(actual)))
                    return false;

                Pop();
            }

            // The position of an entry in a dictionary is not part of its value, so entries are matched by key.
            if (expectedInfo.CollectionKind is StructuralCollectionKind.Dictionary && actualInfo.CollectionKind is StructuralCollectionKind.Dictionary
                && TryGetStructuralDictionaryEntries(expected, out var expectedEntries)
                && TryGetStructuralDictionaryEntries(actual, out var actualEntries))
            {
                return CompareDictionaryEntries(expectedEntries, actualEntries);
            }

            // A set has no meaningful order, so comparing it by position against anything would depend on its internal layout.
            if (options.IgnoreCollectionOrder || expectedInfo.CollectionKind is StructuralCollectionKind.Set || actualInfo.CollectionKind is StructuralCollectionKind.Set)
                return CompareUnordered([.. EnumerateObjects(expected)], [.. EnumerateObjects(actual)], expectedLengths: null, actualLengths: null);

            // Arrays and lists of leaf values are compared without boxing their items. Only a positive result is trusted:
            // the walk below finds the difference to report.
            if (LeafSequencesEqual(expected, expectedInfo.LeafSequenceKind, actual, actualInfo.LeafSequenceKind, options.StringComparison))
                return true;

            return CompareOrdered(expected, actual, lengths: null);
        }

        private bool CompareOrdered(System.Collections.IEnumerable expected, System.Collections.IEnumerable actual, int[]? lengths)
        {
            var index = 0;
            var expectedEnumerator = expected.GetEnumerator();
            var actualEnumerator = actual.GetEnumerator();
            var areEquivalent = false;

            try
            {
                while (true)
                {
                    var expectedHasNext = expectedEnumerator.MoveNext();
                    var actualHasNext = actualEnumerator.MoveNext();

                    if (!expectedHasNext && !actualHasNext)
                    {
                        areEquivalent = true;
                        return true;
                    }

                    PushIndex(index, lengths);

                    if (!expectedHasNext)
                        return Fail(StructuralMissingValue.Instance, actualEnumerator.Current, "Actual collection contains an unexpected item.");

                    if (!actualHasNext)
                        return Fail(expectedEnumerator.Current, StructuralMissingValue.Instance, "Actual collection is missing an item.");

                    if (!AreEquivalent(expectedEnumerator.Current, actualEnumerator.Current))
                        return false;

                    Pop();
                    index++;
                }
            }
            finally
            {
                DisposeEnumerator(expectedEnumerator, ignoreErrors: !areEquivalent);
                DisposeEnumerator(actualEnumerator, ignoreErrors: !areEquivalent);
            }
        }

        private bool CompareUnordered(List<object?> expectedItems, List<object?> actualItems, int[]? expectedLengths, int[]? actualLengths)
        {
            var matches = MatchItems(expectedItems, actualItems, out var matchedActualIndexes);

            for (var expectedIndex = 0; expectedIndex < matches.Length; expectedIndex++)
            {
                if (matches[expectedIndex] >= 0)
                    continue;

                PushIndex(expectedIndex, expectedLengths);
                return Fail(expectedItems[expectedIndex], StructuralMissingValue.Instance, "Actual collection is missing an equivalent item.");
            }

            for (var actualIndex = 0; actualIndex < matchedActualIndexes.Length; actualIndex++)
            {
                if (matchedActualIndexes[actualIndex])
                    continue;

                PushIndex(actualIndex, actualLengths);
                return Fail(StructuralMissingValue.Instance, actualItems[actualIndex], "Actual collection contains an unexpected item.");
            }

            return true;
        }

        /// <summary>
        /// Pairs each expected item with an equivalent actual item, and returns the index of the actual item matched by each
        /// expected item, or -1 when there is none.
        /// </summary>
        private int[] MatchItems(List<object?> expectedItems, List<object?> actualItems, out bool[] matchedActualIndexes)
        {
            var matches = new int[expectedItems.Count];
            matches.AsSpan().Fill(-1);
            matchedActualIndexes = new bool[actualItems.Count];

            // Equal leaves are equivalent, so they are paired through a hash lookup first, and only the remaining items need
            // the quadratic structural search. The lookup is restricted to leaves because hashing an arbitrary object can
            // recurse forever on a cyclic graph.
            Dictionary<object, int>? firstActualIndexByLeaf = null;
            int[]? nextActualIndexWithSameLeaf = null;
            for (var actualIndex = actualItems.Count - 1; actualIndex >= 0; actualIndex--)
            {
                var actualItem = actualItems[actualIndex];
                if (actualItem is null || GetStructuralTypeInfo(actualItem.GetType()).Kind is not StructuralTypeKind.Leaf)
                    continue;

                firstActualIndexByLeaf ??= new Dictionary<object, int>(options.LeafComparer);
                nextActualIndexWithSameLeaf ??= new int[actualItems.Count];
                nextActualIndexWithSameLeaf[actualIndex] = firstActualIndexByLeaf.TryGetValue(actualItem, out var nextIndex) ? nextIndex : -1;
                firstActualIndexByLeaf[actualItem] = actualIndex;
            }

            if (firstActualIndexByLeaf is not null)
            {
                for (var expectedIndex = 0; expectedIndex < expectedItems.Count; expectedIndex++)
                {
                    var expectedItem = expectedItems[expectedIndex];
                    if (expectedItem is null || GetStructuralTypeInfo(expectedItem.GetType()).Kind is not StructuralTypeKind.Leaf)
                        continue;

                    if (firstActualIndexByLeaf.TryGetValue(expectedItem, out var actualIndex) && actualIndex >= 0)
                    {
                        matches[expectedIndex] = actualIndex;
                        matchedActualIndexes[actualIndex] = true;
                        firstActualIndexByLeaf[expectedItem] = nextActualIndexWithSameLeaf![actualIndex];
                    }
                }
            }

            var candidates = new StructuralCandidateIndex(this, actualItems, matchedActualIndexes);
            for (var expectedIndex = 0; expectedIndex < expectedItems.Count; expectedIndex++)
            {
                if (matches[expectedIndex] >= 0)
                    continue;

                var expectedItem = expectedItems[expectedIndex];
                foreach (var actualIndex in candidates.GetCandidates(expectedItem))
                {
                    if (IsEquivalentCandidate(expectedItem, actualItems[actualIndex]))
                    {
                        matches[expectedIndex] = actualIndex;
                        matchedActualIndexes[actualIndex] = true;
                        break;
                    }
                }

                // Callers report the first unmatched expected item, so matching the following ones would be wasted work.
                if (matches[expectedIndex] < 0)
                    break;
            }

            return matches;
        }

        /// <summary>
        /// Finds the items of a collection that can be equivalent to an item of the other one. The items are grouped by type,
        /// then by signature, so the ones that cannot be equivalent are not even enumerated: rejecting them one by one would
        /// take a time quadratic in the number of items.
        /// </summary>
        private sealed class StructuralCandidateIndex(StructuralComparer comparer, List<object?> actualItems, bool[] matchedActualIndexes)
        {
            private List<ActualGroup>? _groups;
            private readonly Dictionary<Type, List<SignatureGroup>> _signatureGroups = [];

            public IEnumerable<int> GetCandidates(object? expectedItem)
            {
                _groups ??= CreateGroups();
                if (expectedItem is null)
                {
                    foreach (var group in _groups)
                    {
                        foreach (var actualIndex in group.Items.GetRemaining(matchedActualIndexes))
                        {
                            yield return actualIndex;
                        }
                    }

                    yield break;
                }

                var expectedInfo = GetStructuralTypeInfo(expectedItem.GetType());
                if (!_signatureGroups.TryGetValue(expectedInfo.Type, out var signatureGroups))
                {
                    signatureGroups = CreateSignatureGroups(expectedInfo);
                    _signatureGroups.Add(expectedInfo.Type, signatureGroups);
                }

                foreach (var group in signatureGroups)
                {
                    // Two objects whose signatures differ have a member whose values differ
                    if (group.Pairing is not null && comparer.ComputeSignature(expectedItem, group.Pairing, expectedSide: true) is { } signature)
                    {
                        if (group.ItemsBySignature.TryGetValue(signature, out var items))
                        {
                            foreach (var actualIndex in items.GetRemaining(matchedActualIndexes))
                            {
                                yield return actualIndex;
                            }
                        }

                        foreach (var actualIndex in group.ItemsWithoutSignature.GetRemaining(matchedActualIndexes))
                        {
                            yield return actualIndex;
                        }
                    }
                    else
                    {
                        foreach (var actualIndex in group.Items.GetRemaining(matchedActualIndexes))
                        {
                            yield return actualIndex;
                        }
                    }
                }
            }

            private List<ActualGroup> CreateGroups()
            {
                var groups = new List<ActualGroup>();
                Dictionary<Type, ActualGroup>? groupsByType = null;
                ActualGroup? nullGroup = null;
                for (var actualIndex = 0; actualIndex < actualItems.Count; actualIndex++)
                {
                    if (matchedActualIndexes[actualIndex])
                        continue;

                    ActualGroup? group;
                    if (actualItems[actualIndex] is { } actualItem)
                    {
                        var type = actualItem.GetType();
                        groupsByType ??= [];
                        if (!groupsByType.TryGetValue(type, out group))
                        {
                            group = new ActualGroup(GetStructuralTypeInfo(type));
                            groupsByType.Add(type, group);
                            groups.Add(group);
                        }
                    }
                    else
                    {
                        if (nullGroup is null)
                        {
                            nullGroup = new ActualGroup(Info: null);
                            groups.Add(nullGroup);
                        }

                        group = nullGroup;
                    }

                    group.Items.Add(actualIndex);
                }

                return groups;
            }

            private List<SignatureGroup> CreateSignatureGroups(StructuralTypeInfo expectedInfo)
            {
                var result = new List<SignatureGroup>(_groups!.Count);
                foreach (var group in _groups)
                {
                    // The hash lookup of the leaves already paired the equal ones
                    if (group.Info is not null && expectedInfo.IsFoundByHash(group.Info))
                        continue;

                    var signatureGroup = new SignatureGroup(group.Items, group.Info is null ? null : comparer.GetSignaturePairing(expectedInfo, group.Info));
                    result.Add(signatureGroup);
                    if (signatureGroup.Pairing is null)
                        continue;

                    foreach (var actualIndex in group.Items.GetRemaining(matchedActualIndexes))
                    {
                        if (comparer.ComputeSignature(actualItems[actualIndex]!, signatureGroup.Pairing, expectedSide: false) is not { } signature)
                        {
                            signatureGroup.ItemsWithoutSignature.Add(actualIndex);
                            continue;
                        }

                        if (!signatureGroup.ItemsBySignature.TryGetValue(signature, out var items))
                        {
                            items = new CandidateList();
                            signatureGroup.ItemsBySignature.Add(signature, items);
                        }

                        items.Add(actualIndex);
                    }
                }

                return result;
            }

            private sealed record ActualGroup(StructuralTypeInfo? Info)
            {
                public CandidateList Items { get; } = new();
            }

            private sealed record SignatureGroup(CandidateList Items, StructuralMemberPairing? Pairing)
            {
                public Dictionary<int, CandidateList> ItemsBySignature { get; } = [];

                public CandidateList ItemsWithoutSignature { get; } = new();
            }

            /// <summary>Indexes in ascending order, that skips the ones at the start that are already matched.</summary>
            private sealed class CandidateList
            {
                private readonly List<int> _indexes = [];
                private int _start;

                public void Add(int index) => _indexes.Add(index);

                public IEnumerable<int> GetRemaining(bool[] matchedActualIndexes)
                {
                    while (_start < _indexes.Count && matchedActualIndexes[_indexes[_start]])
                    {
                        _start++;
                    }

                    for (var i = _start; i < _indexes.Count; i++)
                    {
                        if (!matchedActualIndexes[_indexes[i]])
                            yield return _indexes[i];
                    }
                }
            }
        }

        /// <summary>
        /// Returns the member pairing used to hash values of the two types, or <see langword="null"/> when a hash cannot
        /// tell them apart: the values must both be walked member by member for the hash of their members to matter.
        /// </summary>
        private StructuralMemberPairing? GetSignaturePairing(StructuralTypeInfo expectedInfo, StructuralTypeInfo actualInfo)
        {
            if (expectedInfo.Kind is not StructuralTypeKind.Object || actualInfo.Kind is not StructuralTypeKind.Object
                || expectedInfo.GetSequenceItems is not null || actualInfo.GetSequenceItems is not null
                || (expectedInfo.UsesEquality && expectedInfo == actualInfo))
            {
                return null;
            }

            var pairing = GetStructuralMemberPairing(expectedInfo, actualInfo, options.IgnoreMemberNameCase);
            return pairing.SignaturePairs.Length > 0 ? pairing : null;
        }

        /// <summary>
        /// Hashes the paired members that are declared with the same leaf type on both sides, or that are collections of
        /// such values, so two values whose signatures differ cannot be equivalent. Other members do not contribute, as
        /// values of different runtime types can still be equivalent.
        /// </summary>
        /// <returns>The signature, or <see langword="null"/> when a member holds a collection whose items cannot be hashed.</returns>
        private int? ComputeSignature(object value, StructuralMemberPairing pairing, bool expectedSide)
        {
            var hash = new HashCode();
            foreach (var pair in pairing.SignaturePairs)
            {
                var member = expectedSide ? pair.Expected! : pair.Actual!;
                switch (member.GetValue(value))
                {
                    case null:
                        hash.Add(0);
                        break;

                    case StructuralThrownValue thrown:
                        hash.Add(thrown.ExceptionType);
                        break;

                    case System.Collections.IEnumerable items and not string:
                        if (ComputeItemsSignature(items) is not { } itemsSignature)
                            return null;

                        hash.Add(itemsSignature);
                        break;

                    case var memberValue:
                        hash.Add(options.LeafComparer.GetHashCode(memberValue));
                        break;
                }
            }

            return hash.ToHashCode();
        }

        /// <summary>Hashes the first items of an array or a list of leaf values, or all of them when their order does not matter.</summary>
        private int? ComputeItemsSignature(System.Collections.IEnumerable items)
        {
            // The items of any other type can be compared in another way, such as the ones of a set.
            var type = items.GetType();
            if (!type.IsSZArray && !(type.IsConstructedGenericType && type.GetGenericTypeDefinition() == typeof(List<>)))
                return null;

            var list = (System.Collections.IList)items;
            var hash = list.Count;
            if (options.IgnoreCollectionOrder)
            {
                // The hash is bounded, so it only contains the number of items of a large collection.
                if (list.Count > MaxUnorderedSignatureItems)
                    return hash;

                for (var index = 0; index < list.Count; index++)
                {
                    hash = unchecked(hash + GetItemHashCode(list[index]));
                }

                return hash;
            }

            for (var index = 0; index < list.Count && index < MaxOrderedSignatureItems; index++)
            {
                hash = HashCode.Combine(hash, GetItemHashCode(list[index]));
            }

            return hash;

            int GetItemHashCode(object? item) => item is null ? 0 : options.LeafComparer.GetHashCode(item);
        }

        /// <summary>
        /// Compares dictionaries entry by entry. A key can be equivalent to several keys of the other dictionary when the
        /// case of strings is ignored, so an entry is paired with a key whose value is also equivalent when there is one,
        /// preferring a key that is exactly equal.
        /// </summary>
        private bool CompareDictionaryEntries(List<KeyValuePair<object?, object?>> expectedEntries, List<KeyValuePair<object?, object?>> actualEntries)
        {
            var matches = new int[expectedEntries.Count];
            matches.AsSpan().Fill(-1);
            var valueResults = new StructuralValueResult[expectedEntries.Count];
            var matchedActualIndexes = new bool[actualEntries.Count];
            var exactKeys = StructuralLeafIndex.Create(actualEntries, StructuralLeafEqualityComparer.Ordinal);
            var equivalentKeys = options.StringComparison is StringComparison.Ordinal ? default : StructuralLeafIndex.Create(actualEntries, StructuralLeafEqualityComparer.OrdinalIgnoreCase);
            var candidates = new List<int>();

            for (var expectedIndex = 0; expectedIndex < expectedEntries.Count; expectedIndex++)
            {
                FindKeyCandidates(expectedEntries[expectedIndex].Key);
                if (candidates.Count is 0)
                {
                    if (!IsReporting)
                        return false;

                    continue;
                }

                // Usually, a single key is equivalent. The two entries must be paired for the dictionaries to be equivalent, so
                // their values are compared only once, below, where a difference is reported. Comparing them here too would
                // double the work at each level of nesting.
                if (candidates.Count is 1)
                {
                    Match(expectedIndex, candidates[0], StructuralValueResult.NotCompared);
                    continue;
                }

                foreach (var actualIndex in candidates)
                {
                    if (IsEquivalentCandidate(expectedEntries[expectedIndex].Value, actualEntries[actualIndex].Value))
                    {
                        Match(expectedIndex, actualIndex, StructuralValueResult.Equivalent);
                        break;
                    }
                }

                if (matches[expectedIndex] < 0 && !IsReporting)
                    return false;
            }

            // The remaining entries have no key with an equivalent value. Pairing them with an equivalent key reports the
            // value that differs rather than a missing key.
            for (var expectedIndex = 0; expectedIndex < expectedEntries.Count; expectedIndex++)
            {
                if (matches[expectedIndex] >= 0)
                    continue;

                FindKeyCandidates(expectedEntries[expectedIndex].Key);
                if (candidates.Count > 0)
                {
                    Match(expectedIndex, candidates[0], StructuralValueResult.NotCompared);
                }
            }

            for (var expectedIndex = 0; expectedIndex < expectedEntries.Count; expectedIndex++)
            {
                var expectedEntry = expectedEntries[expectedIndex];
                PushKey(expectedEntry.Key);
                var actualIndex = matches[expectedIndex];
                if (actualIndex < 0)
                    return Fail(expectedEntry.Value, StructuralMissingValue.Instance, "Actual dictionary is missing a key.");

                if (valueResults[expectedIndex] is StructuralValueResult.NotCompared && !AreEquivalent(expectedEntry.Value, actualEntries[actualIndex].Value))
                    return false;

                Pop();
            }

            for (var actualIndex = 0; actualIndex < matchedActualIndexes.Length; actualIndex++)
            {
                if (matchedActualIndexes[actualIndex])
                    continue;

                var actualEntry = actualEntries[actualIndex];
                PushKey(actualEntry.Key);
                return Fail(StructuralMissingValue.Instance, actualEntry.Value, "Actual dictionary contains an unexpected key.");
            }

            return true;

            void Match(int expectedIndex, int actualIndex, StructuralValueResult valueResult)
            {
                matches[expectedIndex] = actualIndex;
                valueResults[expectedIndex] = valueResult;
                matchedActualIndexes[actualIndex] = true;
            }

            // Finds the entries that are not paired yet and whose key is equivalent, the ones with an equal key first.
            void FindKeyCandidates(object? key)
            {
                candidates.Clear();
                var keyInfo = key is null ? null : GetStructuralTypeInfo(key.GetType());
                if (keyInfo is { Kind: StructuralTypeKind.Leaf })
                {
                    foreach (var actualIndex in CandidateIndexes(key!, exactKeys, equivalentKeys, actualEntries))
                    {
                        if (!matchedActualIndexes[actualIndex])
                        {
                            candidates.Add(actualIndex);
                        }
                    }

                    if (candidates.Count > 0)
                        return;
                }

                for (var actualIndex = 0; actualIndex < actualEntries.Count; actualIndex++)
                {
                    if (!matchedActualIndexes[actualIndex] && IsKeyCandidate(key, keyInfo, actualEntries[actualIndex].Key))
                    {
                        candidates.Add(actualIndex);
                    }
                }
            }
        }

        /// <summary>Returns the indexes of the keys equal to a leaf key, the exactly equal ones first.</summary>
        private static IEnumerable<int> CandidateIndexes(object key, StructuralLeafIndex exactKeys, StructuralLeafIndex equivalentKeys, List<KeyValuePair<object?, object?>> actualEntries)
        {
            for (var index = exactKeys.GetFirstIndex(key); index >= 0; index = exactKeys.GetNextIndex(index))
            {
                yield return index;
            }

            for (var index = equivalentKeys.GetFirstIndex(key); index >= 0; index = equivalentKeys.GetNextIndex(index))
            {
                if (!StructuralLeafEqualityComparer.Ordinal.Equals(key, actualEntries[index].Key))
                    yield return index;
            }
        }

        private bool IsKeyCandidate(object? expectedKey, StructuralTypeInfo? expectedKeyInfo, object? actualKey)
        {
            // Every key equal to a leaf of such a type was found through the hash lookup.
            if (expectedKeyInfo is not null && actualKey is not null && expectedKeyInfo.IsFoundByHash(GetStructuralTypeInfo(actualKey.GetType())))
                return false;

            return IsEquivalentCandidate(expectedKey, actualKey);
        }

        private bool CompareMembers(object expected, StructuralTypeInfo expectedInfo, object actual, StructuralTypeInfo actualInfo)
        {
            // A value that exposes nothing to compare keeps its state private. Treating it as equivalent to any other such
            // value would make every assertion on it pass, so its own equality decides.
            if (expectedInfo.MemberSet.Members.Length == 0 && actualInfo.MemberSet.Members.Length == 0)
                return ValuesEqual(expected, actual) || Fail(expected, actual, StructuralValuesDifferReason);

            foreach (var pair in GetStructuralMemberPairing(expectedInfo, actualInfo, options.IgnoreMemberNameCase).Pairs)
            {
                if (pair.Expected is null)
                {
                    PushMember(pair.Actual!.Name);
                    return Fail(StructuralMissingValue.Instance, IsReporting ? pair.Actual.GetValue(actual) : null, "Actual member is unexpected.");
                }

                PushMember(pair.Expected.Name);
                if (pair.Actual is null)
                    return Fail(IsReporting ? pair.Expected.GetValue(expected) : null, StructuralMissingValue.Instance, "Actual member is missing.");

                if (!AreEquivalent(pair.Expected.GetValue(expected), pair.Actual.GetValue(actual)))
                    return false;

                Pop();
            }

            return true;
        }
    }

    /// <summary>
    /// Tracks where the comparison currently is. Segments are pushed and popped as the walk descends and unwinds,
    /// and the string is built only when a difference is found, so a comparison that succeeds formats no path at all.
    /// </summary>
    private sealed class StructuralPath
    {
        public const string Root = "$";

        private const int MaxFormattedSegments = 200;

        private readonly List<StructuralPathSegment> _segments = [];

        public void Push(StructuralPathSegment segment) => _segments.Add(segment);

        public void Pop() => _segments.RemoveAt(_segments.Count - 1);

        public override string ToString()
        {
            var builder = new StringBuilder(Root);
            for (var i = 0; i < _segments.Count; i++)
            {
                // The path of a value nested in thousands of objects, such as a node of a linked list, is not readable.
                if (_segments.Count > MaxFormattedSegments && i == MaxFormattedSegments / 2)
                {
                    var omittedCount = _segments.Count - MaxFormattedSegments;
                    builder.Append("...(").Append(omittedCount.ToString(CultureInfo.InvariantCulture)).Append(" omitted)...");
                    i += omittedCount;
                }

                var segment = _segments[i];
                if (segment.IsKey)
                {
                    builder.Append('[').Append(AssertionFormatter.FormatPathKey(segment.Key)).Append(']');
                }
                else if (segment.MemberName is not null)
                {
                    builder.Append('.').Append(segment.MemberName);
                }
                else if (segment.Lengths is { } lengths)
                {
                    AppendMultiDimensionalIndex(builder, segment.Index, lengths);
                }
                else
                {
                    builder.Append('[').Append(segment.Index.ToString(CultureInfo.InvariantCulture)).Append(']');
                }
            }

            return builder.ToString();
        }

        private static void AppendMultiDimensionalIndex(StringBuilder builder, int flatIndex, int[] lengths)
        {
            // Arrays enumerate their items in row-major order, so the last dimension varies the fastest.
            var indexes = new int[lengths.Length];
            for (var dimension = lengths.Length - 1; dimension >= 0; dimension--)
            {
                indexes[dimension] = flatIndex % lengths[dimension];
                flatIndex /= lengths[dimension];
            }

            builder.Append('[');
            for (var dimension = 0; dimension < indexes.Length; dimension++)
            {
                if (dimension > 0)
                {
                    builder.Append(',');
                }

                builder.Append(indexes[dimension].ToString(CultureInfo.InvariantCulture));
            }

            builder.Append(']');
        }

    }

    private readonly struct StructuralPathSegment
    {
        private StructuralPathSegment(string? memberName, int index, object? key, bool isKey, int[]? lengths)
        {
            MemberName = memberName;
            Index = index;
            Key = key;
            IsKey = isKey;
            Lengths = lengths;
        }

        public string? MemberName { get; }
        public int Index { get; }
        public object? Key { get; }
        public bool IsKey { get; }

        /// <summary>Gets the lengths of the dimensions of the multi-dimensional array the index points into.</summary>
        public int[]? Lengths { get; }

        public static StructuralPathSegment ForMember(string memberName) => new(memberName, index: -1, key: null, isKey: false, lengths: null);

        public static StructuralPathSegment ForIndex(int index, int[]? lengths) => new(memberName: null, index, key: null, isKey: false, lengths);

        public static StructuralPathSegment ForKey(object? key) => new(memberName: null, index: -1, key, isKey: true, lengths: null);
    }

    private enum StructuralTypeKind
    {
        Object,
        Leaf,
        Enumerable,
        MultiDimensionalArray,
        ThrownValue,
        Json,
        Xml,
        StringBuilder,
        FileSystemInfo,
        Regex,

        /// <summary>A type that gives no access to its content without consuming it, such as <see cref="Stream"/>.</summary>
        Opaque,
    }

    /// <summary>What is known of the values of two paired entries.</summary>
    private enum StructuralValueResult
    {
        NotCompared,
        Equivalent,
    }

    private enum StructuralCollectionKind
    {
        Sequence,
        Dictionary,
        Set,
    }

    private enum StructuralJsonShape
    {
        None,
        Object,
        Array,
        String,
        Scalar,
    }

    /// <summary>What the comparison needs to know about a type, computed once per type.</summary>
    private sealed class StructuralTypeInfo(Type type, StructuralTypeKind kind)
    {
        private StructuralMemberSet? _memberSet;

        public Type Type { get; } = type;
        public StructuralTypeKind Kind { get; } = kind;
        public bool IsHashSafeLeaf { get; init; }
        public bool UsesEquality { get; init; }
        public bool IsKeyValuePair { get; init; }
        public StructuralCollectionKind CollectionKind { get; init; }
        public Func<object, System.Collections.IEnumerable>? GetSequenceItems { get; init; }

        /// <summary>Gets whether the type is an array or a list of leaf values that can be compared without boxing them.</summary>
        public LeafSequenceKind LeafSequenceKind { get; init; } = LeafSequenceKind.None;

        /// <summary>Gets how to read the key of an <see cref="IGrouping{TKey, TElement}"/>, which its items do not include.</summary>
        public GroupingKeyAccessor? GroupingKeyAccessor { get; init; }

        /// <summary>Gets whether the values of the type are compared by value with any other number.</summary>
        public bool IsNumber { get; } = Number.IsSupportedType(type);

        /// <summary>Reports whether two equal values of these types are always found through their hash code.</summary>
        public bool IsFoundByHash(StructuralTypeInfo other) => (IsHashSafeLeaf && Type == other.Type) || (IsNumber && other.IsNumber);

        /// <summary>Gets the members, created on first use as only walked types need them. A race creates identical sets.</summary>
        public StructuralMemberSet MemberSet => _memberSet ??= new StructuralMemberSet(Type);
    }

    private sealed class StructuralMemberSet
    {
        public StructuralMemberSet(Type type)
        {
            var members = new List<StructuralMember>();
            var indexByName = new Dictionary<string, int>(StringComparer.Ordinal);
            foreach (var property in type.GetProperties(BindingFlags.Instance | BindingFlags.Public))
            {
                if (property.GetMethod is null || property.GetIndexParameters().Length != 0 || !CanReadStructuralMember(property.PropertyType))
                    continue;

                // A property hidden with the new modifier is listed after the one hiding it, which is the one kept.
                if (indexByName.TryAdd(property.Name, members.Count))
                {
                    members.Add(new StructuralMember(property.Name, property, property.PropertyType));
                }
            }

            foreach (var field in type.GetFields(BindingFlags.Instance | BindingFlags.Public))
            {
                if (CanReadStructuralMember(field.FieldType) && indexByName.TryAdd(field.Name, members.Count))
                {
                    members.Add(new StructuralMember(field.Name, field, field.FieldType));
                }
            }

            Members = [.. members];
            IndexByName = indexByName;
            var identityPairs = new StructuralMemberPair[Members.Length];
            for (var index = 0; index < Members.Length; index++)
            {
                identityPairs[index] = new StructuralMemberPair(Members[index], Members[index]);
            }

            IdentityPairing = new StructuralMemberPairing(identityPairs);
        }

        public StructuralMember[] Members { get; }
        public Dictionary<string, int> IndexByName { get; }
        public StructuralMemberPairing IdentityPairing { get; }
    }

    private sealed class StructuralMemberPairing
    {
        public StructuralMemberPairing(StructuralMemberPair[] pairs)
        {
            Pairs = pairs;
            var signaturePairs = new List<StructuralMemberPair>();
            foreach (var pair in pairs)
            {
                if (pair.Expected is not null && pair.Actual is not null && GetSignatureType(pair.Expected.ValueType) is { } type && type == GetSignatureType(pair.Actual.ValueType))
                {
                    signaturePairs.Add(pair);
                }
            }

            SignaturePairs = [.. signaturePairs];
        }

        /// <summary>Gets the paired members, followed by the unexpected actual members.</summary>
        public StructuralMemberPair[] Pairs { get; }

        /// <summary>Gets the pairs whose values can be hashed to tell two values apart.</summary>
        public StructuralMemberPair[] SignaturePairs { get; }

        private static Type? GetSignatureType(Type type)
        {
            if (type.IsByRef)
            {
                type = type.GetElementType()!;
            }

            type = Nullable.GetUnderlyingType(type) ?? type;

            // The declared type must be the runtime type of every value, which only holds for value types and sealed types.
            if (IsSignatureLeafType(type))
                return type;

            // The type of the items stands for the collections, whose runtime type is checked when they are hashed.
            return GetItemType(type) is { } itemType && IsSignatureLeafType(itemType) ? typeof(IEnumerable<>).MakeGenericType(itemType) : null;

            static bool IsSignatureLeafType(Type type) => (type.IsValueType || type == typeof(string)) && IsHashSafeLeafType(type);

            static Type? GetItemType(Type type)
            {
                if (type.IsSZArray)
                    return type.GetElementType();

                if (!type.IsConstructedGenericType || type.GenericTypeArguments.Length is not 1)
                    return null;

                var definition = type.GetGenericTypeDefinition();
                return definition == typeof(List<>) || definition == typeof(IEnumerable<>) || definition == typeof(ICollection<>) || definition == typeof(IList<>)
                    || definition == typeof(IReadOnlyCollection<>) || definition == typeof(IReadOnlyList<>)
                    ? type.GenericTypeArguments[0]
                    : null;
            }
        }
    }

    private sealed class StructuralMember(string name, MemberInfo member, Type valueType)
    {
        public string Name { get; } = name;
        public Type ValueType { get; } = valueType;

        public object? GetValue(object obj)
        {
            try
            {
                return member switch
                {
                    PropertyInfo property => property.GetValue(obj),
                    FieldInfo field => field.GetValue(obj),
                    _ => throw new UnreachableException(),
                };
            }
            catch (TargetInvocationException ex) when (ex.InnerException is not null)
            {
                // Some getters throw depending on the state of the object, such as IPAddress.ScopeId for an IPv4 address.
                // The exception stands for the value, so two getters throwing the same exception are equivalent.
                return new StructuralThrownValue(ex.InnerException);
            }
        }
    }

    private readonly struct StructuralMemberPair(StructuralMember? expected, StructuralMember? actual)
    {
        public StructuralMember? Expected { get; } = expected;
        public StructuralMember? Actual { get; } = actual;
    }

    private readonly record struct StructuralMemberPairsCacheKey(Type ExpectedType, Type ActualType, bool IgnoreMemberNameCase);

    /// <summary>Indexes the leaf keys of dictionary entries, chaining the indexes of the keys that are equal.</summary>
    private readonly struct StructuralLeafIndex
    {
        private readonly Dictionary<object, int>? _firstIndexes;
        private readonly int[]? _nextIndexes;

        private StructuralLeafIndex(Dictionary<object, int> firstIndexes, int[] nextIndexes)
        {
            _firstIndexes = firstIndexes;
            _nextIndexes = nextIndexes;
        }

        public static StructuralLeafIndex Create(List<KeyValuePair<object?, object?>> entries, StructuralLeafEqualityComparer comparer)
        {
            var firstIndexes = new Dictionary<object, int>(comparer);
            var nextIndexes = new int[entries.Count];
            for (var index = entries.Count - 1; index >= 0; index--)
            {
                var key = entries[index].Key;
                if (key is null || GetStructuralTypeInfo(key.GetType()).Kind is not StructuralTypeKind.Leaf)
                    continue;

                nextIndexes[index] = firstIndexes.TryGetValue(key, out var nextIndex) ? nextIndex : -1;
                firstIndexes[key] = index;
            }

            return new StructuralLeafIndex(firstIndexes, nextIndexes);
        }

        public int GetFirstIndex(object key) => _firstIndexes is not null && _firstIndexes.TryGetValue(key, out var index) ? index : -1;

        public int GetNextIndex(int index) => _nextIndexes![index];
    }

    /// <summary>Compares leaves the way <see cref="StructuralValuesEqual"/> does when they are equal, so a match is always equivalent.</summary>
    private sealed class StructuralLeafEqualityComparer(StringComparer stringComparer) : IEqualityComparer<object>
    {
        public static StructuralLeafEqualityComparer Ordinal { get; } = new(StringComparer.Ordinal);
        public static StructuralLeafEqualityComparer OrdinalIgnoreCase { get; } = new(StringComparer.OrdinalIgnoreCase);

        public new bool Equals(object? x, object? y)
        {
            if (x is string xString && y is string yString)
                return stringComparer.Equals(xString, yString);

            // An integer and a floating-point number with the same value are equivalent.
            return TryCompareNumericValues(x, y, out var areEqual) ? areEqual : object.Equals(x, y);
        }

        public int GetHashCode(object obj)
        {
            if (obj is string value)
                return stringComparer.GetHashCode(value);

            return Number.TryCreate(obj, out var number) ? number.GetHashCode() : obj.GetHashCode();
        }
    }

    private sealed class StructuralDifference(string path, object? expectedValue, object? actualValue, string reason)
    {
        public string Path { get; } = path;
        public object? ExpectedValue { get; } = expectedValue;
        public object? ActualValue { get; } = actualValue;
        public string Reason { get; } = reason;
    }

    private readonly struct StructuralReferencePair(object expected, object actual) : IEquatable<StructuralReferencePair>
    {
        public object Expected { get; } = expected;
        public object Actual { get; } = actual;

        public bool Equals(StructuralReferencePair other)
        {
            return object.ReferenceEquals(Expected, other.Expected)
                && object.ReferenceEquals(Actual, other.Actual);
        }

        public override bool Equals([NotNullWhen(true)] object? obj) => obj is StructuralReferencePair other && Equals(other);

        public override int GetHashCode() => HashCode.Combine(RuntimeHelpers.GetHashCode(Expected), RuntimeHelpers.GetHashCode(Actual));
    }

    private readonly struct StructuralComparisonOptions
    {
        private StructuralComparisonOptions(bool ignoreCollectionOrder, bool ignoreMemberNameCase, bool ignoreStringCase)
        {
            IgnoreCollectionOrder = ignoreCollectionOrder;
            IgnoreMemberNameCase = ignoreMemberNameCase;
            StringComparison = ignoreStringCase ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
            StringComparer = ignoreStringCase ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;
            LeafComparer = ignoreStringCase ? StructuralLeafEqualityComparer.OrdinalIgnoreCase : StructuralLeafEqualityComparer.Ordinal;
        }

        public bool IgnoreCollectionOrder { get; }
        public bool IgnoreMemberNameCase { get; }
        public StringComparison StringComparison { get; }
        public StringComparer StringComparer { get; }
        public StructuralLeafEqualityComparer LeafComparer { get; }

        public static StructuralComparisonOptions Create(EquivalentOptions? options)
        {
            if (options is null)
                return new StructuralComparisonOptions(ignoreCollectionOrder: false, ignoreMemberNameCase: false, ignoreStringCase: false);

            return new StructuralComparisonOptions(options.IgnoreCollectionOrder, options.IgnoreMemberNameCase, options.IgnoreStringCase);
        }
    }
}
