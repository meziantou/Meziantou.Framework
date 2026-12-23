using System.Collections.Concurrent;
using System.Collections.Immutable;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace Meziantou.Framework.Assertions;

public partial class Assert
{
    private static readonly ConcurrentDictionary<Type, MemoryToArrayMethod> MemoryToArrayMethods = new();
    private static readonly ConcurrentDictionary<ImplicitConversionCacheKey, MethodInfo[]> ImplicitConversionMethods = new();
    private static readonly ConcurrentDictionary<Type, ListValuesComparer?> ListValuesComparers = new();
    private static readonly ConcurrentDictionary<Type, ListValuesComparer> ListValuesComparersByElementType = new();
    private static volatile ListValuesComparerLookup? s_lastListValuesComparerLookup;
    private static readonly ConcurrentDictionary<Type, KeyValuePairAccessor> KeyValuePairAccessors = new();
    private static readonly ConcurrentDictionary<Type, object> DefaultImmutableArrays = new();
    private static readonly ConcurrentDictionary<Type, LeafSequenceKind> LeafSequenceKinds = new();
    private const BindingFlags PublicStatic = BindingFlags.Public | BindingFlags.Static;

    /// <summary>Nesting depth from which <see cref="EnumerableValuesEqual"/> starts tracking the pairs it compares to detect cycles.</summary>
    private const int CycleDetectionDepth = 32;

    /// <summary>
    /// Number of sequences compared by one comparison from which <see cref="EnumerableValuesEqual"/> tracks the pairs it
    /// compares, so a pair that is reachable through several references is only compared once.
    /// </summary>
    private const int SharedReferenceDetectionCount = 256;

    [ThreadStatic]
    private static ContentComparisonState? s_contentComparisonState;

    private static bool TryEqualMemory<TExpected, TActual>(TExpected expected, TActual actual, string? message, string? actualExpression, string? expectedExpression)
    {
        if (TryGetMemoryItems(expected, out var expectedItems) && TryGetMemoryItems(actual, out var actualItems))
        {
            Equal(expectedItems, actualItems, message, actualExpression, expectedExpression);
            return true;
        }

        return false;
    }

    private static bool TryNotEqualMemory<TExpected, TActual>(TExpected expected, TActual actual, string? message, string? actualExpression, string? expectedExpression)
    {
        if (TryGetMemoryItems(expected, out var expectedItems) && TryGetMemoryItems(actual, out var actualItems))
        {
            NotEqual(expectedItems, actualItems, message, actualExpression, expectedExpression);
            return true;
        }

        return false;
    }

    private static bool TryGetMemoryItems<T>(T value, [NotNullWhen(true)] out System.Collections.IEnumerable? items)
    {
        items = null;
        if (!MemoryCandidate<T>.IsPossible)
            return false;

        // Memory<T> and ReadOnlyMemory<T> are generic structs. The type test and the flag rule out every other value
        // before the dictionary lookup, which would otherwise run for every value compared through object or an interface.
        if (value is not ValueType)
            return false;

        var type = value.GetType();
        if (!type.IsGenericType)
            return false;

        var toArrayMethod = MemoryToArrayMethods.GetOrAdd(type, GetMemoryToArrayMethod).Method;
        if (toArrayMethod is null)
            return false;

        items = (System.Collections.IEnumerable?)toArrayMethod.Invoke(value, parameters: null);
        return items is not null;
    }

    private static class MemoryCandidate<T>
    {
        /// <summary>
        /// Gets a value indicating whether a value declared as <typeparamref name="T"/> can be a Memory or
        /// ReadOnlyMemory at runtime. Reading the type flags once per instantiation keeps them off the hot path.
        /// </summary>
        public static readonly bool IsPossible =
            typeof(T) == typeof(object)
            || typeof(T).IsInterface
            || typeof(T).IsAbstract
            || IsMemoryType(Nullable.GetUnderlyingType(typeof(T)) ?? typeof(T));
    }

    private static bool IsMemoryType(Type type)
    {
        return type.IsConstructedGenericType
            && (type.GetGenericTypeDefinition() == typeof(Memory<>) || type.GetGenericTypeDefinition() == typeof(ReadOnlyMemory<>));
    }

    private static MemoryToArrayMethod GetMemoryToArrayMethod(Type type)
    {
        if (!IsMemoryType(type))
            return default;

        return new MemoryToArrayMethod(type.GetMethod(nameof(Memory<int>.ToArray), Type.EmptyTypes));
    }

    private static bool ValuesEqual<TExpected, TActual>(TExpected expected, TActual actual, System.Collections.IEqualityComparer? comparer = null)
    {
        if (comparer is not null)
            return comparer.Equals(expected, actual);

        // object.Equals boxes both operands. When both have the same static type, EqualityComparer<T>.Default gives
        // the same answer without allocating, and the JIT devirtualizes it for value types. The types are the same, so the
        // JIT removes the box and the unbox of the cast for value types.
        var sameType = typeof(TExpected) == typeof(TActual);
        if (sameType)
        {
            if (EqualityComparer<TExpected>.Default.Equals(expected, (TExpected)(object?)actual!))
                return true;

            if (typeof(TExpected).IsValueType)
            {
                // Numeric widening and user-defined implicit conversions can only make values of different runtime
                // types compare equal, and a value type has no derived types. Only the structural comparison is left,
                // which still matters for collection-like structs such as ImmutableArray<T> and for pairs and tuples.
                // It never applies to other value types, and would box them, so NotEqual(1, 2) would allocate.
                return ValueTypeMayHaveContent<TExpected>.Value && ContentValuesEqual(expected, actual);
            }
        }
        else if (object.Equals(expected, actual))
        {
            return true;
        }

        if (expected is null || actual is null)
            return false;

        // Numeric widening and user-defined implicit conversions can only make values of different runtime types compare
        // equal. When the runtime types match, Equals has already answered for them, and converting both values to
        // decimal on every mismatch is expensive, so only the structural comparison is left. The check is only a shortcut:
        // two different value types seldom share a runtime type (only through Nullable<T>), so they skip it rather than
        // being boxed for it.
        if ((!typeof(TExpected).IsValueType || !typeof(TActual).IsValueType) && expected.GetType() == actual.GetType())
            return ContentValuesEqual(expected, actual);

        if (TryCompareNumericValues(expected, actual, out var result))
            return result;

        return ContentValuesEqual(expected, actual) || ValuesEqualAfterImplicitConversion(expected, actual);
    }

    /// <summary>
    /// Gets a value indicating whether <see cref="ContentValuesEqual"/> can find two values of the value type
    /// <typeparamref name="T"/> equal: only sequences and generic types, such as key/value pairs and tuples, are compared
    /// by content. A <see cref="Nullable{T}"/> is generic, so a boxed value of its underlying type is still compared.
    /// </summary>
    private static class ValueTypeMayHaveContent<T>
    {
        public static readonly bool Value = typeof(T).IsGenericType || typeof(System.Collections.IEnumerable).IsAssignableFrom(typeof(T));
    }

    /// <summary>
    /// Compares two values that <see cref="object.Equals(object?)"/> reported as different by their content: sequences
    /// and memory item by item, and key/value pairs and tuples component by component, each compared the way
    /// <c>Assert.Equal</c> compares two values.
    /// </summary>
    private static bool ContentValuesEqual<TExpected, TActual>(TExpected expected, TActual actual)
    {
        if (expected is null || actual is null || expected is string || actual is string)
            return false;

        if (expected is System.Collections.IEnumerable expectedEnumerable && actual is System.Collections.IEnumerable actualEnumerable)
            return EnumerableValuesEqual(expectedEnumerable, actualEnumerable);

        if (TryGetMemoryItems(expected, out var expectedItems) && TryGetMemoryItems(actual, out var actualItems))
            return EnumerableValuesEqual(expectedItems, actualItems);

        return ComponentValuesEqual(expected, actual);
    }

    private static bool EnumerableValuesEqual(System.Collections.IEnumerable expected, System.Collections.IEnumerable actual)
    {
        // A default ImmutableArray<T> throws on enumeration. Like a null collection, it only equals another one.
        var expectedIsDefault = IsDefaultImmutableArray(expected);
        var actualIsDefault = IsDefaultImmutableArray(actual);
        if (expectedIsDefault || actualIsDefault)
            return expectedIsDefault && actualIsDefault;

        if (!HaveSameArrayShape(expected, actual))
            return false;

        var state = s_contentComparisonState ??= new ContentComparisonState();
        if (!RuntimeHelpers.TryEnsureSufficientExecutionStack())
            return ContinueOnNewThread(state, () => EnumerableValuesEqual(expected, actual));

        var listComparer = GetCommonListValuesComparer(expected, actual);
        var pair = new ReferencePair(expected, actual);
        var isTracked = false;
        state.Depth++;
        state.SequenceCount++;
        try
        {
            // Two references can lead to the same pair. A collection can contain itself, directly or through other
            // collections: a pair already being compared further up the stack is assumed equal, as any difference is
            // reported by the comparison that is still in progress for that pair. A collection can also be shared by several
            // ones: a pair already found equal is not compared again. Shallow and small comparisons skip the bookkeeping,
            // and so do lists of simple values, which are cheap to compare and contain no other pair.
            if ((state.Depth > CycleDetectionDepth || state.SequenceCount > SharedReferenceDetectionCount) && listComparer is not { HasSimpleItems: true })
            {
                if (state.UnstableDepth == 0 && state.EqualPairs.Contains(pair))
                    return true;

                if (!state.PairsInProgress.Add(pair))
                    return true;

                isTracked = true;
            }

            var result = SequencesEqual(state, expected, actual, listComparer);
            if (!result)
            {
                // The pairs were found equal by assuming that the ones in progress are.
                state.EqualPairs.Clear();
            }
            else if (isTracked && state.UnstableDepth == 0)
            {
                state.EqualPairs.Add(pair);
            }

            return result;
        }
        finally
        {
            if (isTracked)
            {
                state.PairsInProgress.Remove(pair);
            }

            state.Depth--;
            if (state.Depth == 0)
            {
                state.Reset();
            }
        }
    }

    private static bool SequencesEqual(ContentComparisonState state, System.Collections.IEnumerable expected, System.Collections.IEnumerable actual, ListValuesComparer? listComparer)
    {
        if (listComparer is not null)
            return listComparer.ListsEqual(expected, actual);

        if (CompareContentBeyondItems(expected, actual) is { } result)
            return result;

        if (GetSequenceTypeInfo(expected.GetType()).IsMaterialized && GetSequenceTypeInfo(actual.GetType()).IsMaterialized)
            return EnumeratedValuesEqual(expected, actual);

        // An iterator can return the same instance with another content each time, so finding a pair of its items equal says
        // nothing about the next time the pair is found.
        state.UnstableDepth++;
        try
        {
            return EnumeratedValuesEqual(expected, actual);
        }
        finally
        {
            state.UnstableDepth--;
        }
    }

    /// <summary>Continues the comparison on a new thread that shares its state.</summary>
    private static bool ContinueOnNewThread(ContentComparisonState state, Func<bool> compare)
    {
        return CompareOnNewThread(() =>
        {
            s_contentComparisonState = state;
            return compare();
        }, ref state.ThreadCount);
    }

    private static bool EnumeratedValuesEqual(System.Collections.IEnumerable expected, System.Collections.IEnumerable actual)
    {
        var expectedEnumerator = expected.GetEnumerator();
        var actualEnumerator = actual.GetEnumerator();
        var areEqual = false;

        try
        {
            while (true)
            {
                var expectedHasNext = expectedEnumerator.MoveNext();
                var actualHasNext = actualEnumerator.MoveNext();

                if (!expectedHasNext && !actualHasNext)
                {
                    areEqual = true;
                    return true;
                }

                if (expectedHasNext != actualHasNext)
                    return false;

                if (!ValuesEqual(expectedEnumerator.Current, actualEnumerator.Current))
                    return false;
            }
        }
        finally
        {
            DisposeEnumerator(expectedEnumerator, ignoreErrors: !areEqual);
            DisposeEnumerator(actualEnumerator, ignoreErrors: !areEqual);
        }
    }

    /// <summary>Disposes an enumerator. An exception it throws must not replace the difference that was found.</summary>
    private static void DisposeEnumerator(System.Collections.IEnumerator enumerator, bool ignoreErrors)
    {
        try
        {
            (enumerator as IDisposable)?.Dispose();
        }
        catch (Exception) when (ignoreErrors)
        {
        }
    }

    /// <summary>
    /// Gets the comparer that compares two lists with the same element type without boxing their items, or
    /// <see langword="null"/> when their runtime types do not allow it.
    /// </summary>
    /// <remarks>
    /// Items are compared with <see cref="ValuesEqual{TExpected, TActual}"/> on their static type, which gives the same
    /// answer as comparing the boxed items, so the result is exact in both directions.
    /// </remarks>
    private static ListValuesComparer? GetCommonListValuesComparer(System.Collections.IEnumerable expected, System.Collections.IEnumerable actual)
    {
        var expectedType = expected.GetType();
        var actualType = actual.GetType();
        var expectedComparer = GetListValuesComparer(expectedType);
        if (expectedComparer is null || expectedType == actualType)
            return expectedComparer;

        return object.ReferenceEquals(expectedComparer, GetListValuesComparer(actualType)) ? expectedComparer : null;
    }

    private static LeafSequenceKind GetLeafSequenceKind(Type type)
    {
        return LeafSequenceKinds.GetOrAdd(type, CreateLeafSequenceKind);
    }

    private static LeafSequenceKind CreateLeafSequenceKind(Type type)
    {
        if (type == typeof(string[]) || type == typeof(List<string>))
            return LeafSequenceKind.Strings;

        // The other simple values are value types without references, so the items of their arrays can be read as bytes.
        if (type.IsSZArray && type.GetElementType() is { IsValueType: true } itemType && IsHashSafeLeafType(itemType))
            return LeafSequenceKind.UnmanagedArray(RuntimeHelpers.SizeOf(itemType.TypeHandle));

        return LeafSequenceKind.None;
    }

    /// <summary>
    /// Compares two arrays or lists of leaf values without boxing their items, and without code specific to their item
    /// type: compiling such code for each item type would cost more than most assertions save. Returns
    /// <see langword="false"/> when they differ or cannot be compared this way, so only a positive result is meaningful.
    /// </summary>
    /// <remarks>
    /// Items are equal when <see cref="object.Equals(object?)"/> says so, as the value comparison of <c>Assert.Equal</c>
    /// and the walk of <c>Assert.Equivalent</c> compare two leaf values of the same type. Two values of a simple type
    /// whose bits are equal are equal. The converse does not hold (<c>0.0</c> and <c>-0.0</c>, the padding of
    /// <see cref="DateTimeOffset"/>, ...), which only means that such arrays take the general path.
    /// </remarks>
    private static bool LeafSequencesEqual(object expected, LeafSequenceKind expectedKind, object actual, LeafSequenceKind actualKind, StringComparison stringComparison)
    {
        if (expectedKind.ItemSize > 0)
        {
            // Arrays of different types can have equal bits and different values, such as int[] { -1 } and uint[] { uint.MaxValue }.
            return expected.GetType() == actual.GetType() && UnmanagedArraysBitwiseEqual((Array)expected, (Array)actual, expectedKind.ItemSize);
        }

        if (expectedKind.IsStrings && actualKind.IsStrings)
        {
            var expectedItems = GetStrings(expected);
            var actualItems = GetStrings(actual);
            if (expectedItems.Length != actualItems.Length)
                return false;

            for (var i = 0; i < expectedItems.Length; i++)
            {
                // Two null items are equal, and a null item is not equal to a string.
                if (!string.Equals(expectedItems[i], actualItems[i], stringComparison))
                    return false;
            }

            return true;
        }

        return false;

        static ReadOnlySpan<string?> GetStrings(object value) => value is string?[] array ? array : CollectionsMarshal.AsSpan((List<string?>)value);
    }

    private static bool UnmanagedArraysBitwiseEqual(Array expected, Array actual, int itemSize)
    {
        var length = expected.Length;
        if (length != actual.Length)
            return false;

        var byteCount = (long)length * itemSize;
        if (byteCount > int.MaxValue)
            return false;

        // Both arrays are single-dimensional arrays of the same value type without references, whose size is itemSize,
        // so the byte views cover exactly their items.
        var expectedBytes = unsafe(MemoryMarshal.CreateReadOnlySpan(ref MemoryMarshal.GetArrayDataReference(expected), (int)byteCount));
        var actualBytes = unsafe(MemoryMarshal.CreateReadOnlySpan(ref MemoryMarshal.GetArrayDataReference(actual), (int)byteCount));

        return expectedBytes.SequenceEqual(actualBytes);
    }

    /// <summary>Describes how the items of an array or a list of leaf values are compared without boxing them, if they can be.</summary>
    /// <remarks>A class rather than a struct: the dictionary that caches it then shares the code compiled for reference types.</remarks>
    private sealed class LeafSequenceKind
    {
        private LeafSequenceKind(int itemSize, bool isStrings)
        {
            ItemSize = itemSize;
            IsStrings = isStrings;
        }

        public static LeafSequenceKind None { get; } = new(itemSize: 0, isStrings: false);

        public static LeafSequenceKind Strings { get; } = new(itemSize: 0, isStrings: true);

        /// <summary>Gets the size of the items of an array of simple value types, or 0 for any other sequence.</summary>
        public int ItemSize { get; }

        /// <summary>Gets a value indicating whether the sequence is an array or a list of strings.</summary>
        public bool IsStrings { get; }

        /// <summary>Describes a single-dimensional array of a simple value type, whose items are <paramref name="itemSize"/> bytes long.</summary>
        public static LeafSequenceKind UnmanagedArray(int itemSize) => new(itemSize, isStrings: false);
    }

    private static ListValuesComparer? GetListValuesComparer(Type type)
    {
        // Nested collections usually share one type, so remembering the last lookup skips the dictionary for most items.
        var lastLookup = s_lastListValuesComparerLookup;
        if (lastLookup is not null && lastLookup.Type == type)
            return lastLookup.Comparer;

        var comparer = ListValuesComparers.GetOrAdd(type, CreateListValuesComparer);
        s_lastListValuesComparerLookup = new ListValuesComparerLookup(type, comparer);
        return comparer;
    }

    private sealed class ListValuesComparerLookup(Type type, ListValuesComparer? comparer)
    {
        public Type Type { get; } = type;
        public ListValuesComparer? Comparer { get; } = comparer;
    }

    private static ListValuesComparer? CreateListValuesComparer(Type type)
    {
        Type? elementType = null;
        if (type.IsSZArray)
        {
            elementType = type.GetElementType();
        }
        else
        {
            // The items are only a part of such a value.
            if (GetSequenceTypeInfo(type).Kind is not SequenceContentKind.Items)
                return null;

            foreach (var implementedInterface in type.GetInterfaces())
            {
                if (implementedInterface.IsGenericType && implementedInterface.GetGenericTypeDefinition() == typeof(IReadOnlyList<>))
                {
                    // A type that is a list of several element types has no single view to compare.
                    if (elementType is not null)
                        return null;

                    elementType = implementedInterface.GetGenericArguments()[0];
                }
            }
        }

        if (elementType is null || elementType.IsPointer || elementType.IsByRef || elementType.IsByRefLike)
            return null;

        // Comparers are shared per element type, so two list types with the same element type get the same instance.
        return ListValuesComparersByElementType.GetOrAdd(elementType, static elementType => (ListValuesComparer)Activator.CreateInstance(typeof(ListValuesComparer<>).MakeGenericType(elementType))!);
    }

    private abstract class ListValuesComparer
    {
        /// <summary>Gets a value indicating whether the items are values that <see cref="object.Equals(object?)"/> compares, so they contain nothing to walk.</summary>
        public abstract bool HasSimpleItems { get; }

        public abstract bool ListsEqual(object expected, object actual);
    }

    private sealed class ListValuesComparer<T> : ListValuesComparer
    {
        public override bool HasSimpleItems => DefaultEqualityMatchesValueEquality<T>.Value;

        public override bool ListsEqual(object expected, object actual)
        {
            if (TryGetListSpan(expected, out var expectedSpan) && TryGetListSpan(actual, out var actualSpan))
            {
                if (expectedSpan.Length != actualSpan.Length)
                    return false;

                if (BitwiseEquatable<T>.IsSupported)
                    return BitwiseSequenceEqual(expectedSpan, actualSpan);

                for (var i = 0; i < expectedSpan.Length; i++)
                {
                    if (!ValuesEqual(expectedSpan[i], actualSpan[i]))
                        return false;
                }

                return true;
            }

            var expectedList = (IReadOnlyList<T>)expected;
            var actualList = (IReadOnlyList<T>)actual;
            var count = expectedList.Count;
            if (count != actualList.Count)
                return false;

            for (var i = 0; i < count; i++)
            {
                if (!ValuesEqual(expectedList[i], actualList[i]))
                    return false;
            }

            return true;
        }

        private static bool TryGetListSpan(object value, out ReadOnlySpan<T> span)
        {
            switch (value)
            {
                case T[] array:
                    span = array;
                    return true;

                case List<T> list:
                    span = CollectionsMarshal.AsSpan(list);
                    return true;

                case ImmutableArray<T> immutableArray:
                    span = immutableArray.AsSpan();
                    return true;

                default:
                    span = default;
                    return false;
            }
        }
    }

    /// <summary>
    /// Returns <see langword="false"/> when either value is a multidimensional array and the other one is not an array of
    /// the same rank and dimensions. Enumerating such arrays flattens them, so their shape has to be compared separately.
    /// </summary>
    private static bool HaveSameArrayShape(object expected, object actual)
    {
        if (expected is not Array { Rank: > 1 } && actual is not Array { Rank: > 1 })
            return true;

        if (expected is not Array expectedArray || actual is not Array actualArray || expectedArray.Rank != actualArray.Rank)
            return false;

        for (var dimension = 0; dimension < expectedArray.Rank; dimension++)
        {
            if (expectedArray.GetLength(dimension) != actualArray.GetLength(dimension))
                return false;
        }

        return true;
    }

    internal static bool IsDefaultImmutableArray(object? value)
    {
        if (value is not (ValueType and System.Collections.IList))
            return false;

        var type = value.GetType();
        if (!type.IsGenericType || type.GetGenericTypeDefinition() != typeof(ImmutableArray<>))
            return false;

        // ImmutableArray<T>.Equals compares the underlying arrays, so it only equals the default value when it has none.
        return value.Equals(DefaultImmutableArrays.GetOrAdd(type, static type => Activator.CreateInstance(type)!));
    }

    [return: NotNullIfNotNull(nameof(value))]
    private static System.Collections.IEnumerable? NullIfDefaultImmutableArray(System.Collections.IEnumerable? value)
    {
        return IsDefaultImmutableArray(value) ? null : value;
    }

    [return: NotNullIfNotNull(nameof(value))]
    private static IEnumerable<T>? NullIfDefaultImmutableArray<T>(IEnumerable<T>? value)
    {
        // IEnumerable<T> is covariant for the reference types: the array can hold items of a more specific type.
        return value is ImmutableArray<T> { IsDefault: true } || (!typeof(T).IsValueType && IsDefaultImmutableArray(value)) ? null : value;
    }

    /// <inheritdoc cref="NullIfDefaultImmutableArray(System.Collections.IEnumerable?)"/>
    private static ICollection<T>? NullIfDefaultImmutableArray<T>(ICollection<T>? value)
    {
        return value is ImmutableArray<T> { IsDefault: true } ? null : value;
    }

    /// <summary>Fails the assertion when the expected sequence is a default <see cref="ImmutableArray{T}"/>, which throws on enumeration.</summary>
    private static void ThrowIfDefaultImmutableArray<TActual>(System.Collections.IEnumerable expected, string assertionName, TActual actual, string? message, string? actualExpression, string? expectedExpression)
    {
        if (IsDefaultImmutableArray(expected))
            throw new AssertionException(ErrorFormatter.Format(new NullExpectedAssertionError<TActual>(assertionName, actual, actualExpression, expectedExpression, message)));
    }

    /// <summary>
    /// Compares key/value pairs and tuples component by component, so that a collection held in one of their components is
    /// compared by content, the same way it would be as a direct item.
    /// </summary>
    private static bool ComponentValuesEqual(object expected, object actual)
    {
        var expectedType = expected.GetType();
        var actualType = actual.GetType();
        if (!expectedType.IsGenericType || !actualType.IsGenericType)
            return false;

        var genericTypeDefinition = expectedType.GetGenericTypeDefinition();
        if (genericTypeDefinition != actualType.GetGenericTypeDefinition())
            return false;

        var isKeyValuePair = genericTypeDefinition == typeof(KeyValuePair<,>);
        if (!isKeyValuePair && !IsTupleTypeDefinition(genericTypeDefinition))
            return false;

        if (!RuntimeHelpers.TryEnsureSufficientExecutionStack())
            return ContinueOnNewThread(s_contentComparisonState ??= new ContentComparisonState(), () => ComponentValuesEqual(expected, actual));

        if (isKeyValuePair)
        {
            var (expectedKey, expectedValue) = KeyValuePairAccessors.GetOrAdd(expectedType, CreateKeyValuePairAccessor).GetKeyAndValue(expected);
            var (actualKey, actualValue) = KeyValuePairAccessors.GetOrAdd(actualType, CreateKeyValuePairAccessor).GetKeyAndValue(actual);
            return ValuesEqual(expectedKey, actualKey) && ValuesEqual(expectedValue, actualValue);
        }

        if (expected is not ITuple expectedTuple || actual is not ITuple actualTuple || expectedTuple.Length != actualTuple.Length)
            return false;

        for (var i = 0; i < expectedTuple.Length; i++)
        {
            if (!ValuesEqual(expectedTuple[i], actualTuple[i]))
                return false;
        }

        return true;
    }

    private static bool IsTupleTypeDefinition(Type genericTypeDefinition)
    {
        if (genericTypeDefinition.Assembly != typeof(object).Assembly)
            return false;

        var name = genericTypeDefinition.FullName;
        return name is not null && (name.StartsWith("System.ValueTuple`", StringComparison.Ordinal) || name.StartsWith("System.Tuple`", StringComparison.Ordinal));
    }

    private static KeyValuePairAccessor CreateKeyValuePairAccessor(Type type)
    {
        return (KeyValuePairAccessor)Activator.CreateInstance(typeof(KeyValuePairAccessor<,>).MakeGenericType(type.GetGenericArguments()))!;
    }

    private abstract class KeyValuePairAccessor
    {
        public abstract (object? Key, object? Value) GetKeyAndValue(object pair);
    }

    private sealed class KeyValuePairAccessor<TKey, TValue> : KeyValuePairAccessor
    {
        public override (object? Key, object? Value) GetKeyAndValue(object pair)
        {
            var keyValuePair = (KeyValuePair<TKey, TValue>)pair;
            return (keyValuePair.Key, keyValuePair.Value);
        }
    }

    private readonly struct ReferencePair(object expected, object actual) : IEquatable<ReferencePair>
    {
        public object Expected { get; } = expected;
        public object Actual { get; } = actual;

        public bool Equals(ReferencePair other) => object.ReferenceEquals(Expected, other.Expected) && object.ReferenceEquals(Actual, other.Actual);

        public override bool Equals([NotNullWhen(true)] object? obj) => obj is ReferencePair other && Equals(other);

        public override int GetHashCode() => HashCode.Combine(RuntimeHelpers.GetHashCode(Expected), RuntimeHelpers.GetHashCode(Actual));
    }

    private static bool ValuesEqualAfterImplicitConversion<TExpected, TActual>(TExpected expected, TActual actual)
    {
        if (expected is null || actual is null)
            return false;

        return ValuesEqualAfterImplicitConversion(expected, actual, actual.GetType(), out var result) && result
            || ValuesEqualAfterImplicitConversion(actual, expected, expected.GetType());
    }

    private static bool ValuesEqualAfterImplicitConversion<TSource>(TSource source, object target, Type targetType)
    {
        return ValuesEqualAfterImplicitConversion(source, target, targetType, out var result) && result;
    }

    private static bool ValuesEqualAfterImplicitConversion<TSource>(TSource source, object target, Type targetType, out bool result)
    {
        result = false;
        var sourceType = source?.GetType();
        if (sourceType is null || sourceType == targetType)
            return false;

        foreach (var method in ImplicitConversionMethods.GetOrAdd(new ImplicitConversionCacheKey(sourceType, targetType), GetImplicitConversionMethods))
        {
            object? convertedValue;
            try
            {
                convertedValue = method.Invoke(obj: null, [source]);
            }
            catch (TargetInvocationException exception) when (exception.InnerException is not { } innerException || !IsXunitSkipException(innerException))
            {
                // The operator rejects the value, so it has no equal value in the target type.
                continue;
            }

            if (object.Equals(convertedValue, target))
            {
                result = true;
                return true;
            }
        }

        return false;
    }

    private static MethodInfo[] GetImplicitConversionMethods(ImplicitConversionCacheKey key)
    {
        var methods = new List<MethodInfo>();
        AddImplicitConversionMethods(methods, key.SourceType.GetMethods(PublicStatic), key.SourceType, key.TargetType);
        AddImplicitConversionMethods(methods, key.TargetType.GetMethods(PublicStatic), key.SourceType, key.TargetType);

        return methods.Count == 0 ? [] : methods.ToArray();
    }

    private static void AddImplicitConversionMethods(List<MethodInfo> methods, MethodInfo[] candidateMethods, Type sourceType, Type targetType)
    {
        foreach (var method in candidateMethods)
        {
            if (method.Name != "op_Implicit" || method.ReturnType != targetType)
                continue;

            var parameters = method.GetParameters();
            if (parameters.Length == 1 && parameters[0].ParameterType.IsAssignableFrom(sourceType))
            {
                methods.Add(method);
            }
        }
    }

    private readonly struct MemoryToArrayMethod(MethodInfo? method)
    {
        public MethodInfo? Method { get; } = method;
    }

    private readonly struct ImplicitConversionCacheKey(Type sourceType, Type targetType) : IEquatable<ImplicitConversionCacheKey>
    {
        public Type SourceType { get; } = sourceType;
        public Type TargetType { get; } = targetType;

        public bool Equals(ImplicitConversionCacheKey other)
        {
            return SourceType == other.SourceType && TargetType == other.TargetType;
        }

        public override bool Equals([NotNullWhen(true)] object? obj) => obj is ImplicitConversionCacheKey other && Equals(other);

        public override int GetHashCode() => HashCode.Combine(SourceType, TargetType);
    }
}
