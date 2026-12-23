using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace Meziantou.Framework.JavaScriptEngine;

/// <summary>
/// The operations on the elements of a typed array that run no code of the script, on the bytes of the elements with
/// vectorized methods: indexOf, includes, lastIndexOf, fill and reverse. They count their work, so that the limits of the
/// running entry are checked while a large array is processed.
/// </summary>
internal static class TypedArrayElements
{
    // The bytes that are searched between two checks of the limits
    private const int SearchChunkByteLength = 1 << 18;

    /// <summary>
    /// The index of the first (or last) element equal to a value: with IsStrictlyEqual, or with SameValueZero for
    /// <paramref name="findNaN"/> (they only differ for NaN). -1 when there is none.
    /// </summary>
    public static int IndexOf(TypedArrayElementType type, ReadOnlySpan<byte> bytes, JsValue value, bool findNaN, bool last = false)
    {
        // An element is only equal to a value of its content type
        if (BinaryDataOperations.IsBigIntElementType(type) ? !value.IsBigInt : !value.IsNumber)
            return -1;

        // The value must be one of the values of the element type
        var littleEndian = BinaryDataOperations.IsLittleEndian;
        Span<byte> encoded = stackalloc byte[8];
        BinaryDataOperations.NumericToRawBytes(type, value, encoded, littleEndian);
        var kind = SearchKind.Bits;
        if (value.IsNumber)
        {
            var number = value.NumberValue;
            var isFloat = type is TypedArrayElementType.Float16 or TypedArrayElementType.Float32 or TypedArrayElementType.Float64;
            if (double.IsNaN(number))
            {
                if (!findNaN || !isFloat)
                    return -1;

                kind = SearchKind.NaN;
            }
            else if (BinaryDataOperations.RawBytesToNumeric(type, encoded, littleEndian).NumberValue != number)
            {
                return -1;
            }
            else if (number == 0 && isFloat)
            {
                kind = SearchKind.Zero;
            }
        }
        else if (BigIntOperations.Compare(BinaryDataOperations.RawBytesToNumeric(type, encoded, littleEndian).AsBigInt(), value.AsBigInt()) != 0)
        {
            return -1;
        }

        return BinaryDataOperations.GetElementSize(type) switch
        {
            1 => IndexOf(bytes, encoded[0], last),
            2 => IndexOf(AsElements<ushort>(bytes), ReadElement<ushort>(encoded), kind, (ushort)0x7C00, last),
            4 => IndexOf(AsElements<uint>(bytes), ReadElement<uint>(encoded), kind, 0x7F80_0000u, last),
            _ => IndexOf(AsElements<ulong>(bytes), ReadElement<ulong>(encoded), kind, 0x7FF0_0000_0000_0000ul, last),
        };
    }

    private enum SearchKind
    {
        // The bits of the value: two elements are equal when they have the same bits, except zeros and NaN
        Bits,

        // +0 or -0
        Zero,

        // Any NaN
        NaN,
    }

    private static int IndexOf<T>(ReadOnlySpan<T> elements, T value, SearchKind kind, T infinity, bool last)
        where T : unmanaged, IBinaryInteger<T>
    {
        if (kind == SearchKind.Bits)
            return IndexOf(elements, value, last);

        var chunkLength = SearchChunkByteLength / Unsafe.SizeOf<T>();
        if (last)
        {
            var end = elements.Length;
            while (end > 0)
            {
                var start = Math.Max(end - chunkLength, 0);
                CountWork<T>(end - start);
                var index = LastIndexOfZeroOrNaN(elements[start..end], kind, infinity);
                if (index >= 0)
                    return start + index;

                end = start;
            }
        }
        else
        {
            for (var start = 0; start < elements.Length; start += chunkLength)
            {
                var length = Math.Min(chunkLength, elements.Length - start);
                CountWork<T>(length);
                var index = IndexOfZeroOrNaN(elements.Slice(start, length), kind, infinity);
                if (index >= 0)
                    return start + index;
            }
        }

        return -1;
    }

    private static int IndexOf<T>(ReadOnlySpan<T> elements, T value, bool last)
        where T : unmanaged, IEquatable<T>
    {
        var chunkLength = SearchChunkByteLength / Unsafe.SizeOf<T>();
        if (last)
        {
            var end = elements.Length;
            while (end > 0)
            {
                var start = Math.Max(end - chunkLength, 0);
                CountWork<T>(end - start);
                var index = elements[start..end].LastIndexOf(value);
                if (index >= 0)
                    return start + index;

                end = start;
            }
        }
        else
        {
            for (var start = 0; start < elements.Length; start += chunkLength)
            {
                var length = Math.Min(chunkLength, elements.Length - start);
                CountWork<T>(length);
                var index = elements.Slice(start, length).IndexOf(value);
                if (index >= 0)
                    return start + index;
            }
        }

        return -1;
    }

    private static int IndexOfZeroOrNaN<T>(ReadOnlySpan<T> elements, SearchKind kind, T infinity)
        where T : unmanaged, IBinaryInteger<T>
    {
        var i = 0;
        if (CanUseVectors)
        {
            // The vector that has a match is searched by the loop below
            while (elements.Length - i >= Vector<T>.Count && !HasZeroOrNaN(new Vector<T>(elements[i..]), kind, infinity))
            {
                i += Vector<T>.Count;
            }
        }

        for (; i < elements.Length; i++)
        {
            if (IsZeroOrNaN(elements[i], kind, infinity))
                return i;
        }

        return -1;
    }

    private static int LastIndexOfZeroOrNaN<T>(ReadOnlySpan<T> elements, SearchKind kind, T infinity)
        where T : unmanaged, IBinaryInteger<T>
    {
        var end = elements.Length;
        if (CanUseVectors)
        {
            while (end >= Vector<T>.Count && !HasZeroOrNaN(new Vector<T>(elements[(end - Vector<T>.Count)..]), kind, infinity))
            {
                end -= Vector<T>.Count;
            }
        }

        for (var i = end - 1; i >= 0; i--)
        {
            if (IsZeroOrNaN(elements[i], kind, infinity))
                return i;
        }

        return -1;
    }

    // The elements have the byte order of the agent, which is the one of the processor except in a test
    private static bool CanUseVectors => Vector.IsHardwareAccelerated && BinaryDataOperations.IsLittleEndian == BitConverter.IsLittleEndian;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static bool HasZeroOrNaN<T>(Vector<T> elements, SearchKind kind, T infinity)
        where T : unmanaged, IBinaryInteger<T>
    {
        // The elements without their sign bit: doubled, a zero is 0 and a NaN is greater than infinity
        var doubled = elements + elements;
        return kind == SearchKind.Zero ? Vector.EqualsAny(doubled, Vector<T>.Zero) : Vector.GreaterThanAny(doubled, new Vector<T>(infinity + infinity));
    }

    private static bool IsZeroOrNaN<T>(T element, SearchKind kind, T infinity)
        where T : unmanaged, IBinaryInteger<T>
    {
        var doubled = unchecked(element + element);
        return kind == SearchKind.Zero ? T.IsZero(doubled) : doubled > infinity + infinity;
    }

    /// <summary>Writes an encoded element in all the elements.</summary>
    public static void Fill(Span<byte> bytes, ReadOnlySpan<byte> element)
    {
        JsEngine.CountCurrentVectorizedWork(bytes.Length);
        switch (element.Length)
        {
            case 1:
                bytes.Fill(element[0]);
                break;
            case 2:
                AsElements<ushort>(bytes).Fill(ReadElement<ushort>(element));
                break;
            case 4:
                AsElements<uint>(bytes).Fill(ReadElement<uint>(element));
                break;
            default:
                AsElements<ulong>(bytes).Fill(ReadElement<ulong>(element));
                break;
        }
    }

    /// <summary>Reverses the order of the elements.</summary>
    public static void Reverse(Span<byte> bytes, int elementSize)
    {
        JsEngine.CountCurrentVectorizedWork(bytes.Length);
        switch (elementSize)
        {
            case 1:
                bytes.Reverse();
                break;
            case 2:
                AsElements<ushort>(bytes).Reverse();
                break;
            case 4:
                AsElements<uint>(bytes).Reverse();
                break;
            default:
                AsElements<ulong>(bytes).Reverse();
                break;
        }
    }

    /// <summary>Copies bytes between two typed arrays.</summary>
    public static void Copy(ReadOnlySpan<byte> source, Span<byte> target)
    {
        JsEngine.CountCurrentVectorizedWork(source.Length);
        source.CopyTo(target);
    }

    // Safe: the element types are integers, which have no invalid value nor padding
    private static ReadOnlySpan<T> AsElements<T>(ReadOnlySpan<byte> bytes)
        where T : unmanaged, IBinaryInteger<T>
        => unsafe(MemoryMarshal.Cast<byte, T>(bytes));

    private static Span<T> AsElements<T>(Span<byte> bytes)
        where T : unmanaged, IBinaryInteger<T>
        => unsafe(MemoryMarshal.Cast<byte, T>(bytes));

    private static T ReadElement<T>(ReadOnlySpan<byte> bytes)
        where T : unmanaged, IBinaryInteger<T>
        => AsElements<T>(bytes)[0];

    private static void CountWork<T>(int elementCount)
        where T : unmanaged
        => JsEngine.CountCurrentVectorizedWork((long)elementCount * Unsafe.SizeOf<T>());
}
