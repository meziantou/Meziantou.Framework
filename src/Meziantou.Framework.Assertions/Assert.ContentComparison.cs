using System.Collections.Concurrent;
using System.Collections.Specialized;
using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.ExceptionServices;
using System.Runtime.InteropServices;
using System.Xml;

namespace Meziantou.Framework.Assertions;

public partial class Assert
{
    /// <summary>Size of the stack of the threads that continue a comparison too deep for the stack of the calling thread.</summary>
    private const int ComparisonThreadStackSize = 16 * 1024 * 1024;

    /// <summary>Maximum number of threads a single comparison can use, so that an endless value fails instead of exhausting the memory.</summary>
    private const int MaxComparisonThreadCount = 32;

    private static readonly ConcurrentDictionary<Type, SequenceTypeInfo> SequenceTypeInfos = new();

    private static SequenceTypeInfo GetSequenceTypeInfo(Type type)
    {
        return SequenceTypeInfos.GetOrAdd(type, static type => new SequenceTypeInfo(type));
    }

    /// <summary>
    /// Compares what two sequences hold in addition to their items: the names and the text of an <see cref="XmlNode"/>, the
    /// values of a <see cref="NameValueCollection"/>, and the key of an <see cref="IGrouping{TKey, TElement}"/>.
    /// </summary>
    /// <returns>
    /// <see langword="true"/> or <see langword="false"/> when the result is known, or <see langword="null"/> when the
    /// items decide. A sequence of such a type is still compared by its items with any other sequence.
    /// </returns>
    private static bool? CompareContentBeyondItems(object expected, object actual)
    {
        var expectedType = expected.GetType();
        var actualType = actual.GetType();
        if (expectedType.IsArray || actualType.IsArray)
            return null;

        var expectedInfo = GetSequenceTypeInfo(expectedType);
        var actualInfo = expectedType == actualType ? expectedInfo : GetSequenceTypeInfo(actualType);
        if (expectedInfo.Kind != actualInfo.Kind)
            return null;

        return expectedInfo.Kind switch
        {
            SequenceContentKind.XmlNode => XmlNodesEqual(expected, actual),
            SequenceContentKind.NameValueCollection => NameValueCollectionsEqual(expected, actual),
            SequenceContentKind.Grouping when !ValuesEqual(expectedInfo.GroupingKeyAccessor!.GetKey(expected), actualInfo.GroupingKeyAccessor!.GetKey(actual)) => false,
            _ => null,
        };
    }

    private static bool IsClassOrDerivedFrom(Type type, string @namespace, string name)
    {
        // The names are compared, rather than the types, so comparing unrelated sequences does not load the assembly of the type.
        for (var current = type; current is not null; current = current.BaseType)
        {
            if (current.Name == name && current.Namespace == @namespace)
                return true;
        }

        return false;
    }

    /// <summary>Compares two XML nodes by content: names, values, attributes and child nodes, in the same order, like <see cref="System.Xml.Linq.XNode.DeepEquals"/>.</summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static bool XmlNodesEqual(object expected, object actual)
    {
        if (expected is not XmlNode expectedRoot || actual is not XmlNode actualRoot)
            return false;

        // The pending nodes are kept in a stack rather than on the call stack: a document can be deeper than the call stack.
        var pendingNodes = new Stack<(XmlNode Expected, XmlNode Actual)>();
        pendingNodes.Push((expectedRoot, actualRoot));
        while (pendingNodes.TryPop(out var nodes))
        {
            var (expectedNode, actualNode) = nodes;
            if (object.ReferenceEquals(expectedNode, actualNode))
                continue;

            if (!XmlNodeHeadersEqual(expectedNode, actualNode))
                return false;

            var expectedChild = expectedNode.FirstChild;
            var actualChild = actualNode.FirstChild;
            while (expectedChild is not null && actualChild is not null)
            {
                pendingNodes.Push((expectedChild, actualChild));
                expectedChild = expectedChild.NextSibling;
                actualChild = actualChild.NextSibling;
            }

            if (expectedChild is not null || actualChild is not null)
                return false;
        }

        return true;

        static bool XmlNodeHeadersEqual(XmlNode expected, XmlNode actual)
        {
            if (expected.NodeType != actual.NodeType
                || !string.Equals(expected.LocalName, actual.LocalName, StringComparison.Ordinal)
                || !string.Equals(expected.NamespaceURI, actual.NamespaceURI, StringComparison.Ordinal)
                || !string.Equals(expected.Value, actual.Value, StringComparison.Ordinal))
            {
                return false;
            }

            if (expected is XmlDocumentType expectedDocumentType && actual is XmlDocumentType actualDocumentType)
            {
                return string.Equals(expectedDocumentType.PublicId, actualDocumentType.PublicId, StringComparison.Ordinal)
                    && string.Equals(expectedDocumentType.SystemId, actualDocumentType.SystemId, StringComparison.Ordinal)
                    && string.Equals(expectedDocumentType.InternalSubset, actualDocumentType.InternalSubset, StringComparison.Ordinal);
            }

            var expectedAttributes = expected.Attributes;
            var actualAttributes = actual.Attributes;
            var attributeCount = expectedAttributes?.Count ?? 0;
            if (attributeCount != (actualAttributes?.Count ?? 0))
                return false;

            for (var i = 0; i < attributeCount; i++)
            {
                var expectedAttribute = expectedAttributes![i];
                var actualAttribute = actualAttributes![i];
                if (!string.Equals(expectedAttribute.LocalName, actualAttribute.LocalName, StringComparison.Ordinal)
                    || !string.Equals(expectedAttribute.NamespaceURI, actualAttribute.NamespaceURI, StringComparison.Ordinal)
                    || !string.Equals(expectedAttribute.Value, actualAttribute.Value, StringComparison.Ordinal))
                {
                    return false;
                }
            }

            return true;
        }
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static bool NameValueCollectionsEqual(object expected, object actual)
    {
        var expectedValues = (NameValueCollection)expected;
        var actualValues = (NameValueCollection)actual;
        if (expectedValues.Count != actualValues.Count)
            return false;

        for (var i = 0; i < expectedValues.Count; i++)
        {
            if (!string.Equals(expectedValues.GetKey(i), actualValues.GetKey(i), StringComparison.Ordinal))
                return false;

            if (!(expectedValues.GetValues(i) ?? []).AsSpan().SequenceEqual(actualValues.GetValues(i) ?? []))
                return false;
        }

        return true;
    }

    /// <summary>Gets the names and the values of a <see cref="NameValueCollection"/>, whose enumerator only returns the names.</summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    internal static List<KeyValuePair<object?, object?>> GetNameValueCollectionEntries(object value)
    {
        var values = (NameValueCollection)value;
        var entries = new List<KeyValuePair<object?, object?>>(values.Count);
        for (var i = 0; i < values.Count; i++)
        {
            entries.Add(new KeyValuePair<object?, object?>(values.GetKey(i), values.GetValues(i) ?? []));
        }

        return entries;
    }

    /// <summary>
    /// Continues a comparison on a new thread, because the stack of the current one is almost full. Comparing deep values,
    /// such as long linked lists, would otherwise overflow it, which terminates the process.
    /// </summary>
    private static bool CompareOnNewThread(Func<bool> compare, ref int threadCount)
    {
        if (OperatingSystem.IsBrowser() || threadCount >= MaxComparisonThreadCount)
            throw new AssertionException("The values are nested too deeply to be compared.");

        threadCount++;
        try
        {
            var result = false;
            ExceptionDispatchInfo? exception = null;
            var thread = new Thread(() =>
            {
                try
                {
                    result = compare();
                }
                catch (Exception ex)
                {
                    exception = ExceptionDispatchInfo.Capture(ex);
                }
            }, ComparisonThreadStackSize)
            {
                IsBackground = true,
            };
            thread.Start();
            thread.Join();
            exception?.Throw();
            return result;
        }
        finally
        {
            threadCount--;
        }
    }

    /// <summary>Compares two values like <c>Assert.Equal</c>, for the formatter to locate the difference it reports.</summary>
    internal static bool ObjectValuesEqual(object? expected, object? actual) => ValuesEqual(expected, actual);

    internal static int IndexOfFirstDifference(string expected, string actual)
    {
        var length = expected.AsSpan().CommonPrefixLength(actual);

        return length == expected.Length && length == actual.Length ? -1 : GetCharacterStartIndex(expected, actual, length);
    }

    /// <summary>Gets the items of a sequence or of a memory, unless the items are only a part of its content.</summary>
    internal static bool TryGetItems(object value, [NotNullWhen(true)] out System.Collections.IEnumerable? items)
    {
        if (TryGetMemoryItems(value, out items))
            return true;

        if (value is System.Collections.IEnumerable enumerable and not string && !IsDefaultImmutableArray(value)
            && GetSequenceContentKind(enumerable) is not (SequenceContentKind.XmlNode or SequenceContentKind.NameValueCollection))
        {
            items = enumerable;
            return true;
        }

        items = null;
        return false;
    }

    internal static SequenceContentKind GetSequenceContentKind(System.Collections.IEnumerable value)
    {
        var type = value.GetType();

        return type.IsArray ? SequenceContentKind.Items : GetSequenceTypeInfo(type).Kind;
    }

    internal static object? GetGroupingKey(System.Collections.IEnumerable grouping)
    {
        return GetSequenceTypeInfo(grouping.GetType()).GroupingKeyAccessor!.GetKey(grouping);
    }

    internal enum SequenceContentKind
    {
        Items,
        XmlNode,
        NameValueCollection,
        Grouping,
    }

    /// <summary>What the comparison needs to know about a type of sequence, computed once per type.</summary>
    private sealed class SequenceTypeInfo
    {
        public SequenceTypeInfo(Type type)
        {
            if (typeof(System.Collections.ICollection).IsAssignableFrom(type))
            {
                IsMaterialized = true;
            }

            foreach (var implementedInterface in type.GetInterfaces())
            {
                if (!implementedInterface.IsConstructedGenericType)
                    continue;

                var definition = implementedInterface.GetGenericTypeDefinition();
                if (definition == typeof(ICollection<>) || definition == typeof(IReadOnlyCollection<>))
                {
                    IsMaterialized = true;
                }
                else if (definition == typeof(IGrouping<,>) && GroupingKeyAccessor is null)
                {
                    Kind = SequenceContentKind.Grouping;
                    GroupingKeyAccessor = (GroupingKeyAccessor)Activator.CreateInstance(typeof(GroupingKeyAccessor<,>).MakeGenericType(implementedInterface.GetGenericArguments()))!;
                }
            }

            if (IsClassOrDerivedFrom(type, "System.Xml", nameof(XmlNode)))
            {
                Kind = SequenceContentKind.XmlNode;
            }
            else if (IsClassOrDerivedFrom(type, "System.Collections.Specialized", nameof(NameValueCollection)))
            {
                Kind = SequenceContentKind.NameValueCollection;
            }
        }

        public SequenceContentKind Kind { get; }

        public GroupingKeyAccessor? GroupingKeyAccessor { get; }

        /// <summary>
        /// Gets a value indicating whether the sequence stores its items. Any other sequence can return an instance again
        /// after changing its content, such as an iterator that reuses a buffer.
        /// </summary>
        public bool IsMaterialized { get; }
    }

    private abstract class GroupingKeyAccessor
    {
        public abstract object? GetKey(object grouping);
    }

    private sealed class GroupingKeyAccessor<TKey, TElement> : GroupingKeyAccessor
    {
        public override object? GetKey(object grouping) => ((IGrouping<TKey, TElement>)grouping).Key;
    }

    /// <summary>The state of the comparison of two values by content, shared by the threads that continue it.</summary>
    private sealed class ContentComparisonState
    {
        public int Depth;
        public int SequenceCount;
        public int UnstableDepth;
        public int ThreadCount;

        /// <summary>Gets the pairs being compared further up the stack.</summary>
        public HashSet<ReferencePair> PairsInProgress { get; } = [];

        /// <summary>Gets the pairs already found equal by the current comparison.</summary>
        public HashSet<ReferencePair> EqualPairs { get; } = [];

        public void Reset()
        {
            SequenceCount = 0;
            if (EqualPairs.Count > 0)
            {
                // Clear keeps the capacity, so a large comparison would keep its memory for the lifetime of the thread.
                EqualPairs.Clear();
                EqualPairs.TrimExcess();
            }
        }
    }

    /// <summary>
    /// Compares two numbers by value, whatever their types. Returns <see langword="false"/> when one of the values is not a
    /// number, or is of a numeric type that is not known.
    /// </summary>
    private static bool TryCompareNumericValues<TExpected, TActual>(TExpected expected, TActual actual, out bool result)
    {
        if (!Number.TryCreate(expected, out var expectedNumber) || !Number.TryCreate(actual, out var actualNumber))
        {
            result = false;
            return false;
        }

        result = expectedNumber.Equals(actualNumber);
        return true;
    }

    /// <summary>A number of any type, stored without loss.</summary>
    [StructLayout(LayoutKind.Auto)]
    private readonly struct Number : IEquatable<Number>
    {
        private readonly NumberKind _kind;
        private readonly decimal _decimal;
        private readonly double _double;
        private readonly BigInteger _bigInteger;

        private Number(decimal value)
        {
            _kind = NumberKind.Decimal;
            _decimal = value;
        }

        private Number(double value)
        {
            _kind = NumberKind.Double;
            _double = value;
        }

        private Number(BigInteger value)
        {
            _kind = NumberKind.BigInteger;
            _bigInteger = value;
        }

        /// <summary>Reports whether <see cref="TryCreate{T}"/> reads the values of the type.</summary>
        public static bool IsSupportedType(Type type)
        {
            return Type.GetTypeCode(type) is (>= TypeCode.SByte and <= TypeCode.Decimal) ? !type.IsEnum
                : type == typeof(nint)
                    || type == typeof(nuint)
                    || type == typeof(Half)
                    || type == typeof(NFloat)
                    || type == typeof(BigInteger)
                    || type == typeof(Int128)
                    || type == typeof(UInt128);
        }

        public static bool TryCreate<T>(T value, out Number number)
        {
            // Every pattern below tests the runtime type, so an enum is not mistaken for its underlying type: two unrelated
            // enums, or an enum and an integer, are not equal when their numeric values happen to coincide.
            Number? result = value switch
            {
                int v => new Number((decimal)v),
                long v => new Number((decimal)v),
                double v => new Number(v),
                float v => new Number((double)v),
                decimal v => new Number(v),
                byte v => new Number((decimal)v),
                sbyte v => new Number((decimal)v),
                short v => new Number((decimal)v),
                ushort v => new Number((decimal)v),
                uint v => new Number((decimal)v),
                ulong v => new Number((decimal)v),
                nint v => new Number((decimal)v),
                nuint v => new Number((decimal)v),
                Half v => new Number((double)v),
                NFloat v => new Number(v.Value),
                BigInteger v => new Number(v),
                Int128 v => new Number((BigInteger)v),
                UInt128 v => new Number((BigInteger)v),
                _ => null,
            };

            number = result.GetValueOrDefault();
            return result.HasValue;
        }

        public bool Equals(Number other)
        {
            // Two floating-point numbers convert to double without loss, and NaN equals NaN.
            if (_kind is NumberKind.Double && other._kind is NumberKind.Double)
                return _double.Equals(other._double);

            if (_kind is NumberKind.Decimal && other._kind is NumberKind.Decimal)
                return _decimal == other._decimal;

            // Converting a large integer to double rounds it, so integers are compared as integers.
            if (TryGetInteger(out var integer))
                return other.TryGetInteger(out var otherInteger) && integer == otherInteger;

            // Neither number is an integer, so one of them is a decimal and the other one a double: 0.1m equals 0.1.
            return !other.TryGetInteger(out _) && ToDouble().Equals(other.ToDouble());
        }

        /// <summary>Gets a hash code that is the same for two equal numbers, whatever their types.</summary>
        public override int GetHashCode()
        {
            // The integers are compared as integers, so they are hashed as integers: converting a large one to double rounds
            // it, and the result depends on the type and on the trailing zeros of a decimal.
            return _kind switch
            {
                NumberKind.Decimal when decimal.IsInteger(_decimal) => _decimal is >= long.MinValue and <= long.MaxValue ? GetHashCode((long)_decimal) : new BigInteger(_decimal).GetHashCode(),
                NumberKind.Double when double.IsInteger(_double) => _double is >= long.MinValue and < -(double)long.MinValue ? GetHashCode((long)_double) : new BigInteger(_double).GetHashCode(),
                NumberKind.BigInteger => _bigInteger >= long.MinValue && _bigInteger <= long.MaxValue ? GetHashCode((long)_bigInteger) : _bigInteger.GetHashCode(),
                _ => ToDouble().GetHashCode(),
            };
        }

        /// <summary>Gets the hash code of a number that is an integer.</summary>
        public static int GetHashCode(long value) => value.GetHashCode();

        public override bool Equals([NotNullWhen(true)] object? obj) => obj is Number other && Equals(other);

        private bool TryGetInteger(out BigInteger integer)
        {
            switch (_kind)
            {
                case NumberKind.Decimal when decimal.IsInteger(_decimal):
                    integer = new BigInteger(_decimal);
                    return true;

                case NumberKind.Double when double.IsInteger(_double):
                    integer = new BigInteger(_double);
                    return true;

                case NumberKind.BigInteger:
                    integer = _bigInteger;
                    return true;

                default:
                    integer = default;
                    return false;
            }
        }

        /// <summary>Converts a number that is not an integer.</summary>
        private double ToDouble()
        {
            // The conversion rounds 0.1m and 0.1000000000000000000000000000m differently. The division removes the trailing zeros.
            return _kind is NumberKind.Double ? _double : (double)(_decimal / 1.0000000000000000000000000000m);
        }
    }

    private enum NumberKind
    {
        None,
        Decimal,
        Double,
        BigInteger,
    }
}
