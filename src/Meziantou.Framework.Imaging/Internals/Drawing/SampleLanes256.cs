using System.Runtime.CompilerServices;
using System.Runtime.Intrinsics;

namespace Meziantou.Framework.Imaging.Internals;

/// <summary>The operations of <see cref="ISampleLanes{TWords, TFloats}"/> on <see cref="Vector256{T}"/>: 8 pixels in two vectors of samples.</summary>
internal readonly struct SampleLanes256 : ISampleLanes<Vector256<ushort>, Vector256<float>>
{
    public static int WordCount => Vector256<ushort>.Count;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector256<ushort> LoadWords(ReadOnlySpan<ushort> source) => Vector256.Create(source);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static void StoreWords(Vector256<ushort> value, Span<ushort> destination) => value.CopyTo(destination);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector256<ushort> CreatePixels(ulong pixel) => Vector256.Create(pixel).AsUInt16();

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector256<ushort> CreateWords(ushort value) => Vector256.Create(value);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector256<ushort> Add(Vector256<ushort> left, Vector256<ushort> right) => left + right;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector256<ushort> Subtract(Vector256<ushort> left, Vector256<ushort> right) => left - right;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector256<ushort> Multiply(Vector256<ushort> left, Vector256<ushort> right) => left * right;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector256<ushort> ShiftRight8(Vector256<ushort> value) => value >>> 8;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector256<ushort> Min(Vector256<ushort> left, Vector256<ushort> right) => Vector256.Min(left, right);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector256<ushort> Max(Vector256<ushort> left, Vector256<ushort> right) => Vector256.Max(left, right);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector256<ushort> LessThanOrEqual(Vector256<ushort> left, Vector256<ushort> right) => Vector256.LessThanOrEqual(left, right);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector256<ushort> And(Vector256<ushort> left, Vector256<ushort> right) => left & right;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector256<ushort> Select(Vector256<ushort> mask, Vector256<ushort> left, Vector256<ushort> right) => Vector256.ConditionalSelect(mask, left, right);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static bool AreEqual(Vector256<ushort> left, Vector256<ushort> right) => left == right;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static bool AreZero(ReadOnlySpan<uint> coverage) => Vector256.Create(coverage) == Vector256<uint>.Zero;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static void SplitColors(Vector256<ushort> low, Vector256<ushort> high, out Vector256<float> c0, out Vector256<float> c1, out Vector256<float> c2)
    {
        // The first two samples of the pixels, those of the high vector in the odd lanes, then the last two
        var first = (low.AsUInt64() & Vector256.Create(0xFFFF_FFFFul)) | (high.AsUInt64() << 32);
        var last = (low.AsUInt64() >>> 32) | (high.AsUInt64() & Vector256.Create(0xFFFF_FFFF_0000_0000ul));
        var mask = Vector256.Create(0xFFFFu);
        c0 = Vector256.ConvertToSingle((first.AsUInt32() & mask).AsInt32());
        c1 = Vector256.ConvertToSingle((first.AsUInt32() >>> 16).AsInt32());
        c2 = Vector256.ConvertToSingle((last.AsUInt32() & mask).AsInt32());
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static void JoinColors(Vector256<float> c0, Vector256<float> c1, Vector256<float> c2, out Vector256<ushort> low, out Vector256<ushort> high)
    {
        var first = (Vector256.ConvertToInt32Native(c0) | (Vector256.ConvertToInt32Native(c1) << 16)).AsUInt64();
        var last = Vector256.ConvertToInt32Native(c2).AsUInt64();
        low = ((first & Vector256.Create(0xFFFF_FFFFul)) | (last << 32)).AsUInt16();
        high = ((first >>> 32) | (last & Vector256.Create(0xFFFF_FFFF_0000_0000ul))).AsUInt16();
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector256<float> CreateFloats(float value) => Vector256.Create(value);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector256<float> Add(Vector256<float> left, Vector256<float> right) => left + right;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector256<float> Subtract(Vector256<float> left, Vector256<float> right) => left - right;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector256<float> Multiply(Vector256<float> left, Vector256<float> right) => left * right;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector256<float> Divide(Vector256<float> left, Vector256<float> right) => left / right;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector256<float> Sqrt(Vector256<float> value) => Vector256.Sqrt(value);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector256<float> Min(Vector256<float> left, Vector256<float> right) => Vector256.MinNative(left, right);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector256<float> Max(Vector256<float> left, Vector256<float> right) => Vector256.MaxNative(left, right);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector256<float> LessThan(Vector256<float> left, Vector256<float> right) => Vector256.LessThan(left, right);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector256<float> Select(Vector256<float> mask, Vector256<float> left, Vector256<float> right) => Vector256.ConditionalSelect(mask, left, right);
}
